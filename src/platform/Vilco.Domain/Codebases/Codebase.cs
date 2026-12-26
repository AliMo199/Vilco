using Vilco.Domain.Common;
using Vilco.Domain.Organizations;

namespace Vilco.Domain.Codebases;

public enum CodeVersionStatus
{
    Checking,
    Ready,
    Rejected,
}

/// <summary>One state of the code of a project: an uploaded archive, or the last one with an accepted change.</summary>
public sealed class CodeVersion
{
    public const int FileNameMaxLength = 200;

    private CodeVersion()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public int Number { get; private set; }

    public string FileName { get; private set; } = string.Empty;

    public string ArchiveKey { get; private set; } = string.Empty;

    public string ArchiveSha256 { get; private set; } = string.Empty;

    public long ArchiveSizeBytes { get; private set; }

    public CodeVersionStatus Status { get; private set; }

    public string? FailureSummary { get; private set; }

    public string? OverviewJson { get; private set; }

    /// <summary>Results of the project's own checks, for comparison with later changes.</summary>
    public string? ChecksJson { get; private set; }

    /// <summary>The accepted change that led to this version. Null for an upload.</summary>
    public Guid? ChangeId { get; private set; }

    public Guid CreatedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static CodeVersion Upload(
        Guid id,
        Guid projectId,
        int number,
        string fileName,
        string archiveKey,
        string archiveSha256,
        long archiveSizeBytes,
        Guid userId,
        DateTime nowUtc) => new()
        {
            Id = id,
            ProjectId = projectId,
            Number = number,
            FileName = fileName,
            ArchiveKey = archiveKey,
            ArchiveSha256 = archiveSha256,
            ArchiveSizeBytes = archiveSizeBytes,
            CreatedByUserId = userId,
            CreatedAtUtc = nowUtc,
        };

    /// <summary>The version after an accepted change, which was checked before.</summary>
    public static CodeVersion FromChange(
        Guid id,
        CodeVersion previous,
        CodeChange change,
        string archiveKey,
        string archiveSha256,
        long archiveSizeBytes,
        string overviewJson,
        Guid userId,
        DateTime nowUtc)
    {
        var version = Upload(
            id,
            previous.ProjectId,
            previous.Number + 1,
            previous.FileName,
            archiveKey,
            archiveSha256,
            archiveSizeBytes,
            userId,
            nowUtc);
        version.ChangeId = change.Id;
        version.MarkReady(overviewJson, change.ChecksJson);
        return version;
    }

    public void MarkReady(string overviewJson, string? checksJson)
    {
        EnsureChecking();
        Status = CodeVersionStatus.Ready;
        OverviewJson = overviewJson;
        ChecksJson = checksJson;
    }

    public void Reject(string summary)
    {
        EnsureChecking();
        Status = CodeVersionStatus.Rejected;
        FailureSummary = summary.Length > 500 ? summary[..500] : summary;
    }

    private void EnsureChecking()
    {
        if (Status != CodeVersionStatus.Checking)
        {
            throw new DomainRuleException("code_checked", "This version was already checked.");
        }
    }
}

public enum CodeChangeStatus
{
    Running,

    /// <summary>Finished, and waiting for a person to decide.</summary>
    Proposed,
    Accepted,
    Discarded,
    Failed,
    Cancelled,
}

public enum CodeChangeStage
{
    Writing,
    Checking,
}

/// <summary>A change that someone asked for in words. Nothing becomes part of the code until a person accepts it.</summary>
public sealed class CodeChange
{
    public const int RequestMaxLength = 4000;

    /// <summary>The first try and at most two corrections after failed checks.</summary>
    public const int MaxAttempts = 3;

    private CodeChange()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid BaseVersionId { get; private set; }

    public string Request { get; private set; } = string.Empty;

    public bool MayChangeTests { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>The AI connection that was allowed when the change started.</summary>
    public Guid AiRevision { get; private set; }

    public string Model { get; private set; } = string.Empty;

    public CodeChangeStatus Status { get; private set; }

    public CodeChangeStage Stage { get; private set; }

    public int Attempt { get; private set; }

    /// <summary>What the model says about its change. Not proof of anything.</summary>
    public string? Summary { get; private set; }

    public string? ResultKey { get; private set; }

    public string? PatchKey { get; private set; }

    public string? ChecksJson { get; private set; }

    /// <summary>Whether a check that passed before the change does not pass after it. Null when nothing could be compared.</summary>
    public bool? MadeChecksWorse { get; private set; }

    public string? FailureSummary { get; private set; }

    public Guid RequestedByUserId { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static CodeChange Start(
        CodeVersion baseVersion,
        string request,
        bool mayChangeTests,
        string idempotencyKey,
        AiConnection ai,
        Guid userId,
        DateTime nowUtc) => new()
        {
            Id = Guid.CreateVersion7(),
            ProjectId = baseVersion.ProjectId,
            BaseVersionId = baseVersion.Id,
            Request = request,
            MayChangeTests = mayChangeTests,
            IdempotencyKey = idempotencyKey,
            AiRevision = ai.Revision,
            Model = ai.Model,
            Attempt = 1,
            RequestedByUserId = userId,
            CreatedAtUtc = nowUtc,
        };

    public void SetResult(string resultKey, string summary)
    {
        EnsureRunning();
        ResultKey = resultKey;
        Summary = summary;
        Stage = CodeChangeStage.Checking;
    }

    /// <summary>Goes back to the model with what the checks said.</summary>
    public void TryAgain(string checksJson)
    {
        EnsureRunning();
        if (Attempt >= MaxAttempts)
        {
            throw new DomainRuleException("attempts_exhausted", "There are no attempts left.");
        }

        ChecksJson = checksJson;
        Attempt++;
        Stage = CodeChangeStage.Writing;
    }

    public void Propose(string patchKey, string checksJson, bool? madeChecksWorse, DateTime nowUtc)
    {
        Finish(CodeChangeStatus.Proposed, nowUtc);
        PatchKey = patchKey;
        ChecksJson = checksJson;
        MadeChecksWorse = madeChecksWorse;
    }

    public void Fail(string summary, DateTime nowUtc)
    {
        Finish(CodeChangeStatus.Failed, nowUtc);
        FailureSummary = summary.Length > 2000 ? summary[..2000] : summary;
    }

    public void Cancel(DateTime nowUtc) => Finish(CodeChangeStatus.Cancelled, nowUtc);

    public void Accept() => Decide(CodeChangeStatus.Accepted);

    public void Discard() => Decide(CodeChangeStatus.Discarded);

    private void Decide(CodeChangeStatus decision)
    {
        if (Status != CodeChangeStatus.Proposed)
        {
            throw new DomainRuleException("change_decided", "This change is not waiting for a decision.");
        }

        Status = decision;
    }

    private void Finish(CodeChangeStatus status, DateTime nowUtc)
    {
        EnsureRunning();
        Status = status;
        CompletedAtUtc = nowUtc;
    }

    private void EnsureRunning()
    {
        if (Status != CodeChangeStatus.Running)
        {
            throw new DomainRuleException("change_finished", "This change has already finished.");
        }
    }
}
