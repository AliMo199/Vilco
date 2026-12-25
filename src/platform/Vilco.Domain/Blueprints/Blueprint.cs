using Vilco.Domain.Common;

namespace Vilco.Domain.Blueprints;

public enum BlueprintStatus
{
    Draft,
    Approved,
    Discarded,
}

/// <summary>Numbers a project's versions. Its RowVersion stops two people from creating the same number.</summary>
public sealed class ProjectBlueprint
{
    private ProjectBlueprint()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public int LastVersionNumber { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static ProjectBlueprint Create(Guid projectId) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = projectId,
    };

    public int TakeNextVersionNumber() => ++LastVersionNumber;
}

/// <summary>One stored Blueprint document. An approved version can never change or be deleted.</summary>
public sealed class BlueprintVersion
{
    private BlueprintVersion()
    {
    }

    public Guid Id { get; private set; }

    public Guid BlueprintId { get; private set; }

    public Guid RunId { get; private set; }

    public int VersionNumber { get; private set; }

    public string SchemaVersion { get; private set; } = string.Empty;

    public string StorageKey { get; private set; } = string.Empty;

    public string ContentHash { get; private set; } = string.Empty;

    public BlueprintStatus Status { get; private set; }

    public Guid CreatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public Guid? ApprovedByUserId { get; private set; }

    public DateTime? ApprovedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static BlueprintVersion CreateDraft(
        Guid id,
        Guid blueprintId,
        Guid runId,
        int versionNumber,
        string schemaVersion,
        Guid userId,
        DateTime nowUtc) => new()
        {
            Id = id,
            BlueprintId = blueprintId,
            RunId = runId,
            VersionNumber = versionNumber,
            SchemaVersion = schemaVersion,
            CreatedByUserId = userId,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };

    public void SetContent(string storageKey, string contentHash, DateTime nowUtc)
    {
        EnsureDraft();
        StorageKey = storageKey;
        ContentHash = contentHash;
        UpdatedAtUtc = nowUtc;
    }

    public void Approve(Guid userId, DateTime nowUtc)
    {
        EnsureDraft();
        Status = BlueprintStatus.Approved;
        ApprovedByUserId = userId;
        ApprovedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public void Discard(DateTime nowUtc)
    {
        EnsureDraft();
        Status = BlueprintStatus.Discarded;
        UpdatedAtUtc = nowUtc;
    }

    private void EnsureDraft()
    {
        if (Status != BlueprintStatus.Draft)
        {
            throw new DomainRuleException("blueprint_locked", "Only a draft can be changed. Create a new draft instead.");
        }
    }
}
