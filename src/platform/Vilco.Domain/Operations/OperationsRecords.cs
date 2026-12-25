namespace Vilco.Domain.Operations;

/// <summary>An event saved with the change that caused it, then published at least once.</summary>
public sealed class OutboxMessage
{
    public const int LastErrorMaxLength = 500;

    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required string Type { get; init; }

    public int SchemaVersion { get; init; } = 1;

    public required DateTime OccurredAtUtc { get; init; }

    public required string CorrelationId { get; init; }

    public required Guid ProjectId { get; init; }

    public Guid? JobId { get; init; }

    public required string PayloadJson { get; init; }

    public DateTime? DispatchedAtUtc { get; private set; }

    public DateTime NextAttemptAtUtc { get; private set; }

    public int AttemptCount { get; private set; }

    public string? LastError { get; private set; }

    public void MarkDispatched(DateTime nowUtc)
    {
        AttemptCount++;
        DispatchedAtUtc = nowUtc;
        LastError = null;
    }

    public void MarkFailed(string error, DateTime nowUtc)
    {
        AttemptCount++;
        LastError = error.Length > LastErrorMaxLength ? error[..LastErrorMaxLength] : error;
        var delaySeconds = Math.Min(300, Math.Pow(2, Math.Min(AttemptCount, 8)));
        NextAttemptAtUtc = nowUtc.AddSeconds(delaySeconds);
    }
}

/// <summary>Append-only security and activity record. Metadata must never hold secrets or content.</summary>
public sealed class AuditEvent
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public Guid? OrganizationId { get; init; }

    public Guid? ProjectId { get; init; }

    public Guid? ActorUserId { get; init; }

    public required string Action { get; init; }

    public required string ResourceType { get; init; }

    public required Guid ResourceId { get; init; }

    public required string CorrelationId { get; init; }

    public required DateTime OccurredAtUtc { get; init; }

    public string? MetadataJson { get; init; }
}
