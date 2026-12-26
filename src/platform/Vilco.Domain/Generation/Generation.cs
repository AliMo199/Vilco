using Vilco.Domain.Common;

namespace Vilco.Domain.Generation;

public enum GenerationStatus
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public enum GenerationStage
{
    WritingFiles,
    Building,
    Inspecting,
    Packaging,
    Finished,
}

public enum RepairOutcome
{
    Improved,
    NotImproved,
}

public enum QualitySeverity
{
    High,
    Medium,
    Low,
}

public enum CheckStatus
{
    NotRun,
    Passed,
    Failed,
    Warning,
    Blocked,
}

/// <summary>One attempt to turn an approved Blueprint version into a downloadable project.</summary>
public sealed class ProjectGeneration
{
    public const int FailureSummaryMaxLength = 500;
    public const int MaxRepairAttempts = 2;

    private ProjectGeneration()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid BlueprintVersionId { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public GenerationStatus Status { get; private set; }

    public GenerationStage Stage { get; private set; }

    public string? AdapterId { get; private set; }

    public string? AdapterVersion { get; private set; }

    public int FileCount { get; private set; }

    public string? SourceKey { get; private set; }

    public string? ArchiveKey { get; private set; }

    public string? ArchiveSha256 { get; private set; }

    public long ArchiveSizeBytes { get; private set; }

    public string? FailureSummary { get; private set; }

    /// <summary>The version that this one tries to improve. It stays available whatever happens here.</summary>
    public Guid? RepairOfId { get; private set; }

    /// <summary>Zero for a normal generation.</summary>
    public int RepairAttempt { get; private set; }

    public RepairOutcome? RepairOutcome { get; private set; }

    /// <summary>Corrections used for this version: pixels to move down, by Blueprint component.</summary>
    public string? AppliedShiftsJson { get; private set; }

    /// <summary>Corrections that a repair would use. Null when there is nothing worth correcting.</summary>
    public string? ProposedShiftsJson { get; private set; }

    /// <summary>Average similarity of the pages with their designs, from 0 to 1. Null without a comparison.</summary>
    public double? VisualScore { get; private set; }

    public Guid RequestedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static ProjectGeneration Start(
        Guid projectId,
        Guid blueprintVersionId,
        string idempotencyKey,
        Guid requestedByUserId,
        DateTime nowUtc) => new()
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            BlueprintVersionId = blueprintVersionId,
            IdempotencyKey = idempotencyKey,
            RequestedByUserId = requestedByUserId,
            CreatedAtUtc = nowUtc,
        };

    /// <summary>A new version from the same Blueprint with corrected spacing.</summary>
    public static ProjectGeneration StartRepair(
        ProjectGeneration original,
        int attempt,
        string idempotencyKey,
        Guid requestedByUserId,
        DateTime nowUtc)
    {
        if (attempt is < 1 or > MaxRepairAttempts
            || original.Status != GenerationStatus.Succeeded
            || original.ProposedShiftsJson is null)
        {
            throw new DomainRuleException("repair_unavailable", "This version cannot be improved automatically.");
        }

        var repair = Start(
            original.ProjectId,
            original.BlueprintVersionId,
            idempotencyKey,
            requestedByUserId,
            nowUtc);
        repair.RepairOfId = original.Id;
        repair.RepairAttempt = attempt;
        repair.AppliedShiftsJson = original.ProposedShiftsJson;
        return repair;
    }

    public void SetSource(string adapterId, string adapterVersion, int fileCount, string sourceKey)
    {
        EnsureRunning();
        AdapterId = adapterId;
        AdapterVersion = adapterVersion;
        FileCount = fileCount;
        SourceKey = sourceKey;
        Stage = GenerationStage.Building;
    }

    /// <summary>Switches to the files that include what only a build can produce.</summary>
    public void SetBuiltSource(int fileCount, string sourceKey)
    {
        EnsureRunning();
        FileCount = fileCount;
        SourceKey = sourceKey;
        Stage = GenerationStage.Inspecting;
    }

    public void SetInspection(double? visualScore, string? proposedShiftsJson, RepairOutcome? repairOutcome)
    {
        EnsureRunning();
        VisualScore = visualScore;
        ProposedShiftsJson = proposedShiftsJson;
        RepairOutcome = RepairOfId is null ? null : repairOutcome;
        Stage = GenerationStage.Packaging;
    }

    public void Complete(string archiveKey, string archiveSha256, long archiveSizeBytes, DateTime nowUtc)
    {
        Finish(GenerationStatus.Succeeded, nowUtc);
        Stage = GenerationStage.Finished;
        ArchiveKey = archiveKey;
        ArchiveSha256 = archiveSha256;
        ArchiveSizeBytes = archiveSizeBytes;
    }

    public void Fail(string summary, DateTime nowUtc)
    {
        Finish(GenerationStatus.Failed, nowUtc);
        FailureSummary = summary.Length > FailureSummaryMaxLength ? summary[..FailureSummaryMaxLength] : summary;
    }

    public void Cancel(DateTime nowUtc) => Finish(GenerationStatus.Cancelled, nowUtc);

    private void Finish(GenerationStatus status, DateTime nowUtc)
    {
        EnsureRunning();
        Status = status;
        CompletedAtUtc = nowUtc;
    }

    private void EnsureRunning()
    {
        if (Status != GenerationStatus.Running)
        {
            throw new DomainRuleException("generation_finished", "This generation has already finished.");
        }
    }
}

public sealed class GenerationCheck
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid GenerationId { get; init; }

    public required int Position { get; init; }

    public required string Name { get; init; }

    public required CheckStatus Status { get; init; }

    public required int DurationMs { get; init; }

    /// <summary>Output of untrusted code, or the reason why the check did not run.</summary>
    public required string Log { get; init; }
}

/// <summary>A picture of a generated page, for comparison with the original screen.</summary>
public sealed class GenerationCapture
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid GenerationId { get; init; }

    public required int Position { get; init; }

    public required string ScreenName { get; init; }

    public Guid? AssetId { get; init; }

    public required string StorageKey { get; init; }

    public required int Width { get; init; }

    public required int Height { get; init; }

    /// <summary>From 0 to 1, where either picture shows something. Null when it was not compared.</summary>
    public double? Similarity { get; private set; }

    public double? ChangedPixels { get; private set; }

    public int ExpectedElements { get; private set; }

    public int FoundElements { get; private set; }

    /// <summary>A picture that marks what differs. It shows outlines of the design, so it is deleted with it.</summary>
    public string? DifferenceKey { get; private set; }

    public void SetComparison(double similarity, double changedPixels, int expected, int found, string differenceKey)
    {
        Similarity = similarity;
        ChangedPixels = changedPixels;
        ExpectedElements = expected;
        FoundElements = found;
        DifferenceKey = differenceKey;
    }

    public void RemoveDifference() => DifferenceKey = null;
}

/// <summary>Something on a generated page that differs from its design.</summary>
public sealed class QualityIssue
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid CaptureId { get; init; }

    public required int Position { get; init; }

    /// <summary>missing, position, size, typography or color.</summary>
    public required string Kind { get; init; }

    public required QualitySeverity Severity { get; init; }

    public required string ElementName { get; init; }

    public required string Message { get; init; }
}
