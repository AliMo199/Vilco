using Vilco.Domain.Common;

namespace Vilco.Domain.Jobs;

public enum JobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

/// <summary>A durable unit of background work. Workers hold it through an expiring lease.</summary>
public sealed class PlatformJob
{
    public const int FailureSummaryMaxLength = 500;

    private PlatformJob()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public string Type { get; private set; } = string.Empty;

    public Guid SubjectId { get; private set; }

    public string IdempotencyKey { get; private set; } = string.Empty;

    public JobStatus Status { get; private set; }

    public int AttemptCount { get; private set; }

    public int MaxAttempts { get; private set; }

    public string? LeaseOwner { get; private set; }

    public DateTime? LeaseExpiresAtUtc { get; private set; }

    public DateTime AvailableAtUtc { get; private set; }

    public DateTime? CancellationRequestedAtUtc { get; private set; }

    public string? FailureCode { get; private set; }

    public string? FailureSummary { get; private set; }

    public string CorrelationId { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime? StartedAtUtc { get; private set; }

    public DateTime? CompletedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public bool IsTerminal => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Cancelled;

    public static PlatformJob Create(
        Guid projectId,
        string type,
        Guid subjectId,
        string idempotencyKey,
        string correlationId,
        DateTime nowUtc,
        int maxAttempts = 3) => new()
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Type = type,
            SubjectId = subjectId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            Status = JobStatus.Queued,
            MaxAttempts = maxAttempts,
            AvailableAtUtc = nowUtc,
            CreatedAtUtc = nowUtc,
        };

    /// <summary>Cancels queued work now; asks running work to stop at its next checkpoint.</summary>
    public void RequestCancellation(DateTime nowUtc)
    {
        if (IsTerminal)
        {
            throw new DomainRuleException("job_finished", "This job has already finished.");
        }

        CancellationRequestedAtUtc ??= nowUtc;
        if (Status == JobStatus.Queued)
        {
            Finish(JobStatus.Cancelled, nowUtc);
        }
    }

    public void Succeed(DateTime nowUtc) => FinishRunning(JobStatus.Succeeded, nowUtc);

    public void Cancel(DateTime nowUtc) => FinishRunning(JobStatus.Cancelled, nowUtc);

    public void Fail(string code, string summary, DateTime nowUtc)
    {
        FinishRunning(JobStatus.Failed, nowUtc);
        SetFailure(code, summary);
    }

    /// <summary>Requeues with a delay while attempts remain. Returns false when it failed for good.</summary>
    public bool RetryOrFail(string code, string summary, TimeSpan delay, DateTime nowUtc)
    {
        if (AttemptCount >= MaxAttempts)
        {
            Fail(code, summary, nowUtc);
            return false;
        }

        EnsureRunning();
        Status = JobStatus.Queued;
        AvailableAtUtc = nowUtc + delay;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        SetFailure(code, summary);
        return true;
    }

    /// <summary>Waits for other work without using up an attempt.</summary>
    public void Defer(TimeSpan delay, DateTime nowUtc)
    {
        EnsureRunning();
        Status = JobStatus.Queued;
        AttemptCount--;
        AvailableAtUtc = nowUtc + delay;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
    }

    private void FinishRunning(JobStatus status, DateTime nowUtc)
    {
        EnsureRunning();
        Finish(status, nowUtc);
    }

    private void Finish(JobStatus status, DateTime nowUtc)
    {
        Status = status;
        CompletedAtUtc = nowUtc;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        FailureCode = null;
        FailureSummary = null;
    }

    private void SetFailure(string code, string summary)
    {
        FailureCode = code;
        FailureSummary = summary.Length > FailureSummaryMaxLength ? summary[..FailureSummaryMaxLength] : summary;
    }

    private void EnsureRunning()
    {
        if (Status != JobStatus.Running)
        {
            throw new DomainRuleException("job_not_running", $"The job is {Status}, not Running.");
        }
    }
}
