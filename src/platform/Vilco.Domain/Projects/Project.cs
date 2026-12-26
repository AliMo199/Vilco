using Vilco.Domain.Common;

namespace Vilco.Domain.Projects;

public enum GenerationScope
{
    Ui,
    Backend,
    Fullstack,
}

public sealed class Project
{
    public const int NameMaxLength = 120;
    public const int DescriptionMaxLength = 2000;

    private Project()
    {
    }

    public Guid Id { get; private set; }

    public Guid OrganizationId { get; private set; }

    public Guid CreatedByUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string Description { get; private set; } = string.Empty;

    public ProjectStatus Status { get; private set; }

    public GenerationScope GenerationScope { get; private set; }

    public DateTime? ArchivedAtUtc { get; private set; }

    /// <summary>Set when someone deleted the project. It disappears at once, and a job then removes its content.</summary>
    public DateTime? DeletedAtUtc { get; private set; }

    /// <summary>Set when nothing but this empty row is left.</summary>
    public DateTime? PurgedAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public byte[] RowVersion { get; private set; } = [];

    public static Project Create(
        Guid organizationId,
        Guid createdByUserId,
        string name,
        string description,
        GenerationScope scope,
        DateTime nowUtc) => new()
        {
            Id = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            CreatedByUserId = createdByUserId,
            Name = name.Trim(),
            Description = description.Trim(),
            GenerationScope = scope,
            Status = ProjectStatus.Draft,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        };

    public void Update(string name, string description, GenerationScope scope, DateTime nowUtc)
    {
        EnsureNotArchived();
        Name = name.Trim();
        Description = description.Trim();
        GenerationScope = scope;
        UpdatedAtUtc = nowUtc;
    }

    public void TransitionTo(ProjectStatus next, DateTime nowUtc)
    {
        if (!ProjectStatusTransitions.CanTransition(Status, next))
        {
            throw new DomainRuleException(
                "invalid_transition",
                $"A project cannot move from {Status} to {next}.");
        }

        Status = next;
        UpdatedAtUtc = nowUtc;
        if (next == ProjectStatus.Archived)
        {
            ArchivedAtUtc = nowUtc;
        }
    }

    public void MarkDeleted(DateTime nowUtc)
    {
        if (ProjectStatusTransitions.IsActive(Status))
        {
            throw new DomainRuleException(
                "project_busy",
                "Wait until the current work on the project is done, or cancel it. Then delete the project.");
        }

        Name = "Deleted project";
        Description = string.Empty;
        DeletedAtUtc ??= nowUtc;
    }

    public void MarkPurged(DateTime nowUtc) => PurgedAtUtc = nowUtc;

    /// <summary>Checks that design files may be added or removed in the current state.</summary>
    public void EnsureDesignChangeAllowed()
    {
        EnsureNotArchived();
        if (ProjectStatusTransitions.IsActive(Status))
        {
            throw new DomainRuleException(
                "project_busy",
                "Design files cannot change while the project is being processed.");
        }
    }

    private void EnsureNotArchived()
    {
        if (Status == ProjectStatus.Archived)
        {
            throw new DomainRuleException("project_archived", "This project is archived and read-only.");
        }
    }
}
