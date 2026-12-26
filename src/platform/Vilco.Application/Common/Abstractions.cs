using Microsoft.EntityFrameworkCore;
using Vilco.Domain.Analysis;
using Vilco.Domain.Blueprints;
using Vilco.Domain.Codebases;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Domain.Operations;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;
using Vilco.Domain.Requirements;

namespace Vilco.Application.Common;

public interface IVilcoDbContext
{
    DbSet<Organization> Organizations { get; }

    DbSet<AiConnection> AiConnections { get; }

    DbSet<Project> Projects { get; }

    DbSet<DesignAsset> DesignAssets { get; }

    DbSet<AssetVariant> AssetVariants { get; }

    DbSet<DesignAnalysisRun> AnalysisRuns { get; }

    DbSet<DesignScreen> DesignScreens { get; }

    DbSet<DesignElement> DesignElements { get; }

    DbSet<DesignToken> DesignTokens { get; }

    DbSet<ScreenLink> ScreenLinks { get; }

    DbSet<AnalysisArtifact> AnalysisArtifacts { get; }

    DbSet<ModelExecution> ModelExecutions { get; }

    DbSet<RequirementQuestion> RequirementQuestions { get; }

    DbSet<ProjectRequirement> Requirements { get; }

    DbSet<RequirementDecision> RequirementDecisions { get; }

    DbSet<ProjectBlueprint> Blueprints { get; }

    DbSet<BlueprintVersion> BlueprintVersions { get; }

    DbSet<ProjectGeneration> Generations { get; }

    DbSet<GenerationCheck> GenerationChecks { get; }

    DbSet<GenerationCapture> GenerationCaptures { get; }

    DbSet<QualityIssue> QualityIssues { get; }

    DbSet<CodeVersion> CodeVersions { get; }

    DbSet<CodeChange> CodeChanges { get; }

    DbSet<UsageRecord> UsageRecords { get; }

    DbSet<PlatformJob> Jobs { get; }

    DbSet<OutboxMessage> OutboxMessages { get; }

    DbSet<AuditEvent> AuditEvents { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

/// <summary>The caller and correlation ID for the current request or job.</summary>
public interface IRequestContext
{
    Guid UserId { get; }

    string CorrelationId { get; }
}

public sealed record DirectoryUser(Guid Id, string Email, string DisplayName);

public interface IUserDirectory
{
    /// <summary>Finds an account whose email address has been confirmed.</summary>
    Task<DirectoryUser?> FindConfirmedByEmailAsync(string email, CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, DirectoryUser>> GetAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken);
}

public interface IObjectStorage
{
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken);

    /// <summary>Returns null when the object does not exist.</summary>
    Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken);

    /// <summary>Succeeds when the object is already gone.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken);

    /// <summary>Deletes every object whose key starts with the prefix, which must end with a slash.</summary>
    Task DeletePrefixAsync(string prefix, CancellationToken cancellationToken);

    Task CheckAsync(CancellationToken cancellationToken);
}

public sealed record ContentLink(string Url, DateTime ExpiresAtUtc);

public enum ContentKind
{
    Variant,
    Capture,
    Difference,
    Archive,
    Code,
    Patch,
}

public interface IContentLinkService
{
    ContentLink Create(ContentKind kind, Guid id);

    /// <summary>Returns null for tampered or expired tokens.</summary>
    (ContentKind Kind, Guid Id)? Read(string token);
}

public interface IEventPublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);

    Task CheckAsync(CancellationToken cancellationToken);
}

public sealed record Page<T>(IReadOnlyList<T> Items, int PageNumber, int PageSize, int TotalCount);

public static class Paging
{
    public const int MaxPageSize = 100;

    public static async Task<Page<T>> ToPageAsync<T>(
        this IQueryable<T> query,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var number = Math.Clamp(pageNumber, 1, 100_000);
        var size = Math.Clamp(pageSize, 1, MaxPageSize);
        var total = await query.CountAsync(cancellationToken);
        var items = await query.Skip((number - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new Page<T>(items, number, size, total);
    }
}

public static class Validate
{
    public static string RequiredText(string? value, string field, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new RequestInvalidException(field, "This field is required.");
        }

        return WithinLength(trimmed, field, maxLength);
    }

    public static string OptionalText(string? value, string field, int maxLength) =>
        WithinLength(value?.Trim() ?? string.Empty, field, maxLength);

    public static TEnum DefinedEnum<TEnum>(TEnum value, string field)
        where TEnum : struct, Enum =>
        Enum.IsDefined(value) ? value : throw new RequestInvalidException(field, "This value is not supported.");

    private static string WithinLength(string value, string field, int maxLength) =>
        value.Length <= maxLength
            ? value
            : throw new RequestInvalidException(field, $"Use at most {maxLength} characters.");
}
