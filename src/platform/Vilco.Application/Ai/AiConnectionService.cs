using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.Organizations;

namespace Vilco.Application.Ai;

/// <summary>What the AI service needs for one request, with the key in plain text. Never stored or logged.</summary>
public sealed record AiConnectionData(
    string Kind,
    string? BaseUrl,
    string? ApiKey,
    string Model,
    decimal InputPrice,
    decimal OutputPrice)
{
    public override string ToString() => $"{Kind} {Model}";
}

public sealed record AiModels(IReadOnlyList<string> Models, string? FailureCode);

public sealed record AiTestResult(string? FailureCode, int LatencyMs);

/// <summary>Finds out what an AI service can do.</summary>
public interface IAiConnectionTester
{
    Task<AiModels> ListModelsAsync(AiConnectionData connection, CancellationToken cancellationToken);

    Task<AiTestResult> TestAsync(AiConnectionData connection, CancellationToken cancellationToken);
}

/// <summary>Encrypts keys for one organization. A value copied to another organization cannot be read there.</summary>
public interface ISecretProtector
{
    string Protect(Guid organizationId, string secret);

    /// <summary>Returns null when the encryption keys of the server are gone.</summary>
    string? Unprotect(Guid organizationId, string protectedSecret);
}

public sealed record AiConnectionRequest(
    AiProviderKind Kind,
    string? BaseUrl,
    string? Model,
    string? ApiKey,
    decimal? InputPrice,
    decimal? OutputPrice,
    int? ContextTokens = null);

public sealed record AiConnectionDto(
    AiProviderKind Kind,
    string? BaseUrl,
    string Model,
    bool HasKey,
    decimal InputPrice,
    decimal OutputPrice,
    int ContextTokens,
    DateTime UpdatedAtUtc);

public sealed record AiConnectionStateDto(AiConnectionDto? Connection);

public sealed record AiModelsDto(IReadOnlyList<string> Models, string? Problem);

public sealed record AiTestDto(bool Works, string? Problem, int LatencyMs);

public sealed class AiConnectionService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    ISecretProtector secrets,
    IAiConnectionTester tester,
    TimeProvider clock)
{
    private const int KeyMaxLength = 500;

    // List prices per million tokens, checked on 2026-12-26. People can change them.
    private static readonly Dictionary<string, (decimal Input, decimal Output)> KnownPrices = new(StringComparer.Ordinal)
    {
        ["claude-sonnet-5-6"] = (2, 10),
        ["gpt-6.1-terra"] = (1, 5),
    };

    public async Task<AiConnectionStateDto> GetAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Member, cancellationToken);
        var connection = await FindAsync(organizationId, cancellationToken);
        return new AiConnectionStateDto(connection is null ? null : ToDto(connection));
    }

    public async Task<AiConnectionStateDto> SaveAsync(
        Guid organizationId,
        AiConnectionRequest input,
        CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Admin, cancellationToken);
        var (kind, baseUrl) = ReadDestination(input);
        var model = Validate.RequiredText(input.Model, "model", AiConnection.ModelMaxLength);
        var prices = ReadPrices(input, kind, model);
        var contextTokens = input.ContextTokens ?? (kind == AiProviderKind.Compatible ? 16_000 : 200_000);
        if (contextTokens is < 4_000 or > 2_000_000)
        {
            throw new RequestInvalidException("contextTokens", "Enter a number between 4,000 and 2,000,000.");
        }

        var connection = await FindAsync(organizationId, cancellationToken);
        if (connection is null)
        {
            connection = AiConnection.Create(organizationId);
            database.AiConnections.Add(connection);
        }

        var key = Validate.OptionalText(input.ApiKey, "apiKey", KeyMaxLength);
        var protectedKey = key.Length > 0
            ? secrets.Protect(organizationId, key)
            : connection.CanReuseKey(kind, baseUrl) ? connection.ProtectedKey : null;
        if (protectedKey is null && kind != AiProviderKind.Compatible)
        {
            throw new RequestInvalidException("apiKey", "Enter the API key of this provider.");
        }

        connection.Configure(kind, baseUrl, model, protectedKey, prices.Input, prices.Output, contextTokens, request.UserId, clock.GetUtcNow().UtcDateTime);
        activity.Audit(
            "ai_connection.saved",
            "organization",
            organizationId,
            organizationId,
            metadata: new { kind = kind.ToString(), host = DescribeHost(kind, baseUrl), model });
        await database.SaveChangesAsync(cancellationToken);
        return new AiConnectionStateDto(ToDto(connection));
    }

    public async Task RemoveAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Admin, cancellationToken);
        if (await FindAsync(organizationId, cancellationToken) is { } connection)
        {
            database.AiConnections.Remove(connection);
            activity.Audit("ai_connection.removed", "organization", organizationId, organizationId);
            await database.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Asks a service which models it has, before anything is saved.</summary>
    public async Task<AiModelsDto> ListModelsAsync(
        Guid organizationId,
        AiConnectionRequest input,
        CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Admin, cancellationToken);
        var (kind, baseUrl) = ReadDestination(input);
        var key = Validate.OptionalText(input.ApiKey, "apiKey", KeyMaxLength);
        if (key.Length == 0
            && await FindAsync(organizationId, cancellationToken) is { } saved
            && saved.CanReuseKey(kind, baseUrl))
        {
            key = secrets.Unprotect(organizationId, saved.ProtectedKey!) ?? string.Empty;
        }

        var result = await tester.ListModelsAsync(
            new AiConnectionData(Name(kind), baseUrl, key.Length > 0 ? key : null, string.Empty, 0, 0),
            cancellationToken);
        return new AiModelsDto(result.Models, Explain(result.FailureCode));
    }

    /// <summary>Sends a small test picture with one word through the saved connection.</summary>
    public async Task<AiTestDto> TestAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Admin, cancellationToken);
        var connection = await FindAsync(organizationId, cancellationToken)
            ?? throw new ResourceNotFoundException("AI connection");
        var data = Open(connection);
        if (data is null)
        {
            return new AiTestDto(false, Explain("key_missing"), 0);
        }

        var result = await tester.TestAsync(data, cancellationToken);
        return new AiTestDto(result.FailureCode is null, Explain(result.FailureCode), result.LatencyMs);
    }

    /// <summary>Returns null when the stored key can no longer be read.</summary>
    public AiConnectionData? Open(AiConnection connection)
    {
        var key = connection.ProtectedKey is null
            ? null
            : secrets.Unprotect(connection.OrganizationId, connection.ProtectedKey);
        return connection.ProtectedKey is not null && key is null
            ? null
            : new AiConnectionData(
                Name(connection.Kind),
                connection.BaseUrl,
                key,
                connection.Model,
                connection.InputPrice,
                connection.OutputPrice);
    }

    /// <summary>Where screens go, for people to read.</summary>
    public static string DescribeHost(AiProviderKind kind, string? baseUrl) => kind switch
    {
        AiProviderKind.Anthropic => "api.anthropic.com",
        AiProviderKind.OpenAi => "api.openai.com",
        _ => new Uri(baseUrl!).Authority,
    };

    private static string Name(AiProviderKind kind) => kind.ToString().ToLowerInvariant();

    private static (AiProviderKind Kind, string? BaseUrl) ReadDestination(AiConnectionRequest input)
    {
        var kind = Validate.DefinedEnum(input.Kind, "kind");
        if (kind != AiProviderKind.Compatible)
        {
            return (kind, null);
        }

        // Whether the address may be reached is decided where the connection is opened.
        var text = Validate.RequiredText(input.BaseUrl, "baseUrl", AiConnection.BaseUrlMaxLength);
        return Uri.TryCreate(text, UriKind.Absolute, out var url)
            && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            && url is { UserInfo: "", Query: "", Fragment: "" }
                ? (kind, url.AbsoluteUri.TrimEnd('/'))
                : throw new RequestInvalidException("baseUrl", "Enter an address such as http://localhost:11434/v1.");
    }

    private static (decimal Input, decimal Output) ReadPrices(AiConnectionRequest input, AiProviderKind kind, string model)
    {
        if (input is { InputPrice: { } entered, OutputPrice: { } output })
        {
            return entered is >= 0 and <= 10_000 && output is >= 0 and <= 10_000
                ? (entered, output)
                : throw new RequestInvalidException("inputPrice", "Enter prices between 0 and 10,000 dollars.");
        }

        if (KnownPrices.TryGetValue(model, out var known) && kind != AiProviderKind.Compatible)
        {
            return known;
        }

        return kind == AiProviderKind.Compatible
            ? (0, 0)
            : throw new RequestInvalidException(
                "inputPrice",
                "Vilco does not know the prices of this model. Enter them, so that the monthly cost limit works.");
    }

    private static string? Explain(string? code) => code switch
    {
        null => null,
        "unreachable" => "Nothing answered at this address. Check that the service is running and that the server that runs Vilco can reach it.",
        "address_not_allowed" =>
            "This server does not connect to private addresses, or the address is public without https. The operator of the server can allow private addresses.",
        "invalid_address" => "This is not an address of an AI service.",
        "key_missing" => "Enter the API key again.",
        "key_rejected" => "The service does not accept this API key.",
        "model_missing" => "The service does not have this model.",
        "cannot_see" => "The model answers, but it cannot read pictures. It can change code, but not analyze designs. For designs, choose a model that supports images, often called a vision model.",
        "unusable_answer" => "The model does not answer in the format that Vilco needs. Try a larger one.",
        "not_an_ai_service" => "Something answered, but it is not an AI service with the interface of OpenAI. The address often ends with /v1.",
        _ => "The service rejected the request.",
    };

    private static AiConnectionDto ToDto(AiConnection connection) => new(
        connection.Kind,
        connection.BaseUrl,
        connection.Model,
        connection.ProtectedKey is not null,
        connection.InputPrice,
        connection.OutputPrice,
        connection.ContextTokens,
        connection.UpdatedAtUtc);

    private Task<AiConnection?> FindAsync(Guid organizationId, CancellationToken cancellationToken) =>
        database.AiConnections.FirstOrDefaultAsync(
            connection => connection.OrganizationId == organizationId,
            cancellationToken);
}
