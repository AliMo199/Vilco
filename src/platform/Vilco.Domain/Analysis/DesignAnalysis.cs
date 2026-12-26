using Vilco.Domain.Common;
using Vilco.Domain.Organizations;

namespace Vilco.Domain.Analysis;

/// <summary>Local analysis uses fixed rules. External analysis sends screens to the AI service of the organization.</summary>
public enum AnalysisMode
{
    Local,
    External,
}

public enum AnalysisRunStatus
{
    Running,
    Completed,
    Failed,
    Cancelled,
}

public enum ScreenStatus
{
    Pending,
    Ready,
    Failed,
    Cancelled,
}

public enum EvidenceStatus
{
    Observed,
    Inferred,
    UserConfirmed,
    ManuallyEdited,
    Unknown,
    Conflicted,
}

public enum ReviewStatus
{
    Pending,
    Accepted,
    Rejected,
    NeedsClarification,
}

public sealed class DesignAnalysisRun
{
    private DesignAnalysisRun()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public AnalysisMode Mode { get; private set; }

    public string? Provider { get; private set; }

    public string? Model { get; private set; }

    /// <summary>The revision of the AI connection that was allowed when the analysis started.</summary>
    public Guid? AiRevision { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public AnalysisRunStatus Status { get; private set; }

    public string? FailureSummary { get; private set; }

    public string SharedPatternsJson { get; private set; } = "[]";

    public Guid RequestedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static DesignAnalysisRun Start(
        Guid projectId,
        AnalysisMode mode,
        AiConnection? ai,
        string idempotencyKey,
        Guid requestedByUserId,
        DateTime nowUtc) => new()
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Mode = mode,
            Provider = ai is null ? null : ai.Kind.ToString(),
            Model = ai?.Model,
            AiRevision = ai?.Revision,
            IdempotencyKey = idempotencyKey,
            Status = AnalysisRunStatus.Running,
            RequestedByUserId = requestedByUserId,
            CreatedAtUtc = nowUtc,
        };

    public void Complete(string sharedPatternsJson, DateTime nowUtc)
    {
        Finish(AnalysisRunStatus.Completed, nowUtc);
        SharedPatternsJson = sharedPatternsJson;
    }

    public void Fail(string summary, DateTime nowUtc)
    {
        Finish(AnalysisRunStatus.Failed, nowUtc);
        FailureSummary = summary;
    }

    public void Cancel(DateTime nowUtc) => Finish(AnalysisRunStatus.Cancelled, nowUtc);

    /// <summary>Used when a screen is deleted, so none of its text remains.</summary>
    public void ReplaceSharedPatterns(string sharedPatternsJson) => SharedPatternsJson = sharedPatternsJson;

    private void Finish(AnalysisRunStatus status, DateTime nowUtc)
    {
        if (Status != AnalysisRunStatus.Running)
        {
            throw new DomainRuleException("analysis_finished", "This analysis has already finished.");
        }

        Status = status;
        CompletedAtUtc = nowUtc;
    }
}

public sealed class DesignScreen
{
    public const int NameMaxLength = 120;
    public const int PurposeMaxLength = 500;

    private DesignScreen()
    {
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    public Guid AssetId { get; private set; }

    public int Position { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Purpose { get; private set; } = string.Empty;

    public int Width { get; private set; }

    public int Height { get; private set; }

    public ScreenStatus Status { get; private set; }

    public string? FailureSummary { get; private set; }

    public string WarningsJson { get; private set; } = "[]";

    public ReviewStatus ReviewStatus { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static DesignScreen Create(Guid runId, Guid assetId, int position, string name, int width, int height) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            RunId = runId,
            AssetId = assetId,
            Position = position,
            Name = name.Length > NameMaxLength ? name[..NameMaxLength] : name,
            Width = width,
            Height = height,
        };

    public void MarkReady(string name, string purpose, string warningsJson)
    {
        Status = ScreenStatus.Ready;
        Name = name;
        Purpose = purpose;
        WarningsJson = warningsJson;
    }

    public void MarkFailed(string summary)
    {
        Status = ScreenStatus.Failed;
        FailureSummary = summary;
    }

    public void MarkCancelled() => Status = ScreenStatus.Cancelled;

    public void Review(string name, string purpose, ReviewStatus review)
    {
        Name = name;
        Purpose = purpose;
        ReviewStatus = review;
    }
}

/// <summary>Position and size as fractions of the screen.</summary>
public readonly record struct ElementBounds(double X, double Y, double Width, double Height)
{
    private const double Tolerance = 0.001;

    public bool IsValid =>
        double.IsFinite(X + Y + Width + Height)
        && X >= 0
        && Y >= 0
        && Width > 0
        && Height > 0
        && X + Width <= 1 + Tolerance
        && Y + Height <= 1 + Tolerance;
}

public sealed class DesignElement
{
    public const int KeyMaxLength = 80;
    public const int NameMaxLength = 120;
    public const int TextMaxLength = 2000;

    private DesignElement()
    {
    }

    public Guid Id { get; private set; }

    public Guid ScreenId { get; private set; }

    public Guid? ParentId { get; private set; }

    public string Key { get; private set; } = string.Empty;

    public int Position { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string? Text { get; private set; }

    public double X { get; private set; }

    public double Y { get; private set; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    /// <summary>What the analysis claimed. User edits do not change it.</summary>
    public EvidenceStatus OriginEvidence { get; private set; }

    public string? Confidence { get; private set; }

    /// <summary>Measured colors and sizes, when the element rests on a measurement.</summary>
    public string? StyleJson { get; private set; }

    public bool IsEdited { get; private set; }

    public ReviewStatus ReviewStatus { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public EvidenceStatus EvidenceStatus =>
        IsEdited ? EvidenceStatus.ManuallyEdited
        : ReviewStatus == ReviewStatus.Accepted ? EvidenceStatus.UserConfirmed
        : OriginEvidence;

    public static DesignElement FromAnalysis(
        Guid id,
        Guid screenId,
        Guid? parentId,
        string key,
        int position,
        string type,
        string name,
        string? text,
        ElementBounds bounds,
        EvidenceStatus evidence,
        string confidence,
        string? styleJson = null)
    {
        var element = new DesignElement
        {
            Id = id,
            ScreenId = screenId,
            ParentId = parentId,
            Key = key,
            Position = position,
            OriginEvidence = evidence,
            Confidence = confidence,
            StyleJson = styleJson,
        };
        element.SetContent(type, name, text, bounds);
        return element;
    }

    public static DesignElement AddedByUser(
        Guid screenId,
        int position,
        string type,
        string name,
        string? text,
        ElementBounds bounds)
    {
        var id = Guid.CreateVersion7();
        var element = new DesignElement
        {
            Id = id,
            ScreenId = screenId,
            Key = $"user-{id:N}",
            Position = position,
            OriginEvidence = EvidenceStatus.ManuallyEdited,
            IsEdited = true,
            ReviewStatus = ReviewStatus.Accepted,
        };
        element.SetContent(type, name, text, bounds);
        return element;
    }

    public void Review(string type, string name, string? text, ElementBounds bounds, ReviewStatus review)
    {
        IsEdited |= (type, name, text, bounds) != (Type, Name, Text, new ElementBounds(X, Y, Width, Height));
        SetContent(type, name, text, bounds);
        ReviewStatus = review;
    }

    public void Accept() => ReviewStatus = ReviewStatus.Accepted;

    private void SetContent(string type, string name, string? text, ElementBounds bounds)
    {
        if (!bounds.IsValid)
        {
            throw new DomainRuleException("invalid_bounds", "The element must lie inside the screen.");
        }

        Type = type;
        Name = name;
        Text = text;
        (X, Y, Width, Height) = (bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }
}

public sealed class DesignToken
{
    public const int ValueMaxLength = 100;

    private DesignToken()
    {
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    public string Category { get; private set; } = string.Empty;

    public string Name { get; private set; } = string.Empty;

    public string Value { get; private set; } = string.Empty;

    public int UsageCount { get; private set; }

    public bool IsEdited { get; private set; }

    public ReviewStatus ReviewStatus { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static DesignToken Create(Guid runId, string category, string name, string value, int usageCount) => new()
    {
        Id = Guid.CreateVersion7(),
        RunId = runId,
        Category = category,
        Name = name,
        Value = value,
        UsageCount = usageCount,
    };

    public void Review(string value, ReviewStatus review)
    {
        IsEdited |= value != Value;
        Value = value;
        ReviewStatus = review;
    }
}

/// <summary>A guess that an element leads to another screen. Nothing uses it until the user accepts it.</summary>
public sealed class ScreenLink
{
    private ScreenLink()
    {
    }

    public Guid Id { get; private set; }

    public Guid RunId { get; private set; }

    public Guid FromScreenId { get; private set; }

    public Guid ElementId { get; private set; }

    public Guid ToScreenId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public ReviewStatus ReviewStatus { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static ScreenLink Create(Guid runId, Guid fromScreenId, Guid elementId, Guid toScreenId, string reason) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            RunId = runId,
            FromScreenId = fromScreenId,
            ElementId = elementId,
            ToScreenId = toScreenId,
            Reason = reason,
        };

    public void Review(ReviewStatus review) => ReviewStatus = review;
}

/// <summary>An immutable JSON document produced by one analysis stage.</summary>
public sealed class AnalysisArtifact
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid RunId { get; init; }

    public Guid? ScreenId { get; init; }

    public required string Kind { get; init; }

    public required string SchemaVersion { get; init; }

    public required string StorageKey { get; init; }

    public required string Sha256 { get; init; }

    public required DateTime CreatedAtUtc { get; init; }
}

/// <summary>One request to an external model, recorded even when it failed.</summary>
public sealed class ModelExecution
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid ProjectId { get; init; }

    public required Guid RunId { get; init; }

    /// <summary>Null for changes to code.</summary>
    public Guid? ScreenId { get; init; }

    public required string Provider { get; init; }

    public required string Model { get; init; }

    public required string PromptVersion { get; init; }

    public required string Outcome { get; init; }

    public required int InputTokens { get; init; }

    public required int OutputTokens { get; init; }

    public required decimal EstimatedCostUsd { get; init; }

    public required int LatencyMs { get; init; }

    public string? ProviderRequestId { get; init; }

    public required string CorrelationId { get; init; }

    public required DateTime OccurredAtUtc { get; init; }
}
