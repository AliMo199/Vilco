namespace Vilco.Domain.Operations;

/// <summary>What an organization used. It holds no names or content, and it outlives the project it belongs to.</summary>
public sealed class UsageRecord
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid OrganizationId { get; init; }

    /// <summary>Empty for work that no person started directly.</summary>
    public Guid? UserId { get; init; }

    public required Guid ProjectId { get; init; }

    /// <summary>The generation or analysis that this belongs to.</summary>
    public required Guid SubjectId { get; init; }

    /// <summary>One of <see cref="UsageOperations"/>. The operation also decides the unit.</summary>
    public required string Operation { get; init; }

    public required long Quantity { get; init; }

    public decimal EstimatedCostUsd { get; init; }

    public required DateTime OccurredAtUtc { get; init; }
}

public static class UsageOperations
{
    /// <summary>Counts generations and repairs.</summary>
    public const string Generation = "generation";

    /// <summary>Seconds in the sandbox.</summary>
    public const string Build = "build_seconds";

    /// <summary>Counts screens.</summary>
    public const string Analysis = "analyzed_screens";

    /// <summary>Counts changes to existing code.</summary>
    public const string CodeChange = "code_change";

    /// <summary>Counts tokens. The only operation with a cost.</summary>
    public const string Ai = "ai_tokens";
}
