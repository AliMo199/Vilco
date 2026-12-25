using Vilco.Domain.Analysis;

namespace Vilco.Domain.Requirements;

public enum RequirementType
{
    Functional,
    NonFunctional,
    Constraint,
    Assumption,
}

public enum RequirementPriority
{
    Critical,
    High,
    Medium,
    Low,
}

public enum QuestionStatus
{
    Open,
    Answered,
    Undecided,
}

/// <summary>A question about behavior that a screenshot cannot show.</summary>
public sealed class RequirementQuestion
{
    public const int AnswerTextMaxLength = 200;

    private RequirementQuestion()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    /// <summary>Stays the same across analyses, so answers survive when the same question comes up again.</summary>
    public string Key { get; private set; } = string.Empty;

    public int Position { get; private set; }

    public string Subject { get; private set; } = string.Empty;

    public string Prompt { get; private set; } = string.Empty;

    public string Reason { get; private set; } = string.Empty;

    public string OptionsJson { get; private set; } = "[]";

    public string SubjectIdsJson { get; private set; } = "[]";

    /// <summary>False when the latest analysis no longer raises this question.</summary>
    public bool IsCurrent { get; private set; }

    public QuestionStatus Status { get; private set; }

    public string? AnswerValue { get; private set; }

    public string? AnswerText { get; private set; }

    public Guid? AnsweredByUserId { get; private set; }

    public DateTime? AnsweredAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static RequirementQuestion Create(Guid projectId, string key) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = projectId,
        Key = key,
    };

    public void Describe(
        int position,
        string subject,
        string prompt,
        string reason,
        string optionsJson,
        string subjectIdsJson)
    {
        Position = position;
        Subject = subject;
        Prompt = prompt;
        Reason = reason;
        OptionsJson = optionsJson;
        SubjectIdsJson = subjectIdsJson;
        IsCurrent = true;
    }

    public void Retire() => IsCurrent = false;

    public void Answer(string value, string? text, Guid userId, DateTime nowUtc)
    {
        Status = QuestionStatus.Answered;
        AnswerValue = value;
        AnswerText = text;
        AnsweredByUserId = userId;
        AnsweredAtUtc = nowUtc;
    }

    public void LeaveUndecided(Guid userId, DateTime nowUtc)
    {
        Answer(string.Empty, null, userId, nowUtc);
        Status = QuestionStatus.Undecided;
        AnswerValue = null;
    }

    /// <summary>Used when the chosen option no longer exists, such as a screen that was removed.</summary>
    public void Reopen()
    {
        Status = QuestionStatus.Open;
        AnswerValue = null;
        AnswerText = null;
    }
}

public sealed class ProjectRequirement
{
    public const int TitleMaxLength = 300;
    public const int DescriptionMaxLength = 2000;

    private ProjectRequirement()
    {
    }

    public Guid Id { get; private set; }

    public Guid ProjectId { get; private set; }

    public Guid? QuestionId { get; private set; }

    public int Number { get; private set; }

    public string Title { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public RequirementType Type { get; private set; }

    public RequirementPriority Priority { get; private set; }

    public EvidenceStatus EvidenceStatus { get; private set; }

    public ReviewStatus ReviewStatus { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public string Key => $"REQ-{Number}";

    public static ProjectRequirement Create(Guid projectId, int number, Guid? questionId, DateTime nowUtc) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = projectId,
        Number = number,
        QuestionId = questionId,
        Priority = RequirementPriority.Medium,
        CreatedAtUtc = nowUtc,
        UpdatedAtUtc = nowUtc,
    };

    public void SetFromAnswer(string title, RequirementType type, bool isDecided, DateTime nowUtc)
    {
        Title = title.Length > TitleMaxLength ? title[..TitleMaxLength] : title;
        Type = type;
        EvidenceStatus = isDecided ? EvidenceStatus.UserConfirmed : EvidenceStatus.Unknown;
        ReviewStatus = isDecided ? ReviewStatus.Accepted : ReviewStatus.NeedsClarification;
        UpdatedAtUtc = nowUtc;
    }

    public void Reject(DateTime nowUtc)
    {
        ReviewStatus = ReviewStatus.Rejected;
        UpdatedAtUtc = nowUtc;
    }

    public void Edit(
        string title,
        string description,
        RequirementType type,
        RequirementPriority priority,
        ReviewStatus review,
        DateTime nowUtc)
    {
        Title = title;
        Description = description;
        Type = type;
        Priority = priority;
        ReviewStatus = review;
        EvidenceStatus = EvidenceStatus.ManuallyEdited;
        UpdatedAtUtc = nowUtc;
    }
}

/// <summary>Append-only history of what each requirement said and who changed it.</summary>
public sealed class RequirementDecision
{
    public Guid Id { get; init; } = Guid.CreateVersion7();

    public required Guid RequirementId { get; init; }

    public required string Title { get; init; }

    public required string Description { get; init; }

    public required RequirementType Type { get; init; }

    public required RequirementPriority Priority { get; init; }

    public required ReviewStatus ReviewStatus { get; init; }

    public required Guid DecidedByUserId { get; init; }

    public required DateTime DecidedAtUtc { get; init; }
}
