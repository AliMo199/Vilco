using Vilco.Domain.Common;

namespace Vilco.Domain.Organizations;

public enum AiProviderKind
{
    Anthropic,
    OpenAi,

    /// <summary>Any server with OpenAI's chat interface, including one on the owner's computer.</summary>
    Compatible,
}

/// <summary>
/// The AI service that an organization chose. Saving it is also the permission to send screens there, so a change of
/// address, provider or model starts a new revision, and work that was allowed for the old one stops.
/// </summary>
public sealed class AiConnection
{
    public const int ModelMaxLength = 100;
    public const int BaseUrlMaxLength = 300;

    private AiConnection()
    {
    }

    public Guid OrganizationId { get; private set; }

    public Guid Revision { get; private set; }

    public AiProviderKind Kind { get; private set; }

    /// <summary>Only for compatible servers.</summary>
    public string? BaseUrl { get; private set; }

    public string Model { get; private set; } = string.Empty;

    /// <summary>Encrypted. It never leaves the platform except to the AI service itself.</summary>
    public string? ProtectedKey { get; private set; }

    /// <summary>US dollars per million tokens. Zero for a model on the owner's own computer.</summary>
    public decimal InputPrice { get; private set; }

    public decimal OutputPrice { get; private set; }

    /// <summary>How much text the model can take at once. Local models often take less than they could.</summary>
    public int ContextTokens { get; private set; }

    public Guid ConfiguredByUserId { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static AiConnection Create(Guid organizationId) => new() { OrganizationId = organizationId };

    /// <summary>A stored key only belongs to the address it was entered for. Otherwise it could be sent elsewhere.</summary>
    public bool CanReuseKey(AiProviderKind kind, string? baseUrl) =>
        ProtectedKey is not null && Kind == kind && string.Equals(BaseUrl, baseUrl, StringComparison.Ordinal);

    public void Configure(
        AiProviderKind kind,
        string? baseUrl,
        string model,
        string? protectedKey,
        decimal inputPrice,
        decimal outputPrice,
        int contextTokens,
        Guid userId,
        DateTime nowUtc)
    {
        if (kind != AiProviderKind.Compatible && protectedKey is null)
        {
            throw new DomainRuleException("ai_key_required", "Enter the API key of this provider.");
        }

        if (Kind != kind || BaseUrl != baseUrl || Model != model || Revision == Guid.Empty)
        {
            Revision = Guid.CreateVersion7();
        }

        Kind = kind;
        BaseUrl = baseUrl;
        Model = model;
        ProtectedKey = protectedKey;
        InputPrice = inputPrice;
        OutputPrice = outputPrice;
        ContextTokens = contextTokens;
        ConfiguredByUserId = userId;
        UpdatedAtUtc = nowUtc;
    }
}
