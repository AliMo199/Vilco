namespace Vilco.Domain.Projects;

public enum ProjectStatus
{
    Draft,
    Uploading,
    Processing,
    AnalysisReady,
    NeedsInput,
    BlueprintReview,
    BlueprintApproved,
    Generating,
    Building,
    Testing,
    Repairing,
    ExportReady,
    Failed,
    Cancelled,
    Archived,
}

public static class ProjectStatusTransitions
{
    private static readonly Dictionary<ProjectStatus, ProjectStatus[]> Allowed = new()
    {
        [ProjectStatus.Draft] = [ProjectStatus.Uploading],
        [ProjectStatus.Uploading] = [ProjectStatus.Processing, ProjectStatus.Draft],
        [ProjectStatus.Processing] = [ProjectStatus.AnalysisReady, ProjectStatus.Failed, ProjectStatus.Cancelled],
        [ProjectStatus.AnalysisReady] =
            [ProjectStatus.NeedsInput, ProjectStatus.BlueprintReview, ProjectStatus.Processing],
        [ProjectStatus.NeedsInput] = [ProjectStatus.BlueprintReview, ProjectStatus.Processing],
        [ProjectStatus.BlueprintReview] =
            [ProjectStatus.BlueprintApproved, ProjectStatus.NeedsInput, ProjectStatus.Processing],
        [ProjectStatus.BlueprintApproved] =
            [ProjectStatus.Generating, ProjectStatus.BlueprintReview, ProjectStatus.Processing],
        [ProjectStatus.Generating] = [ProjectStatus.Building, ProjectStatus.Failed, ProjectStatus.Cancelled],
        [ProjectStatus.Building] =
            [ProjectStatus.Testing, ProjectStatus.ExportReady, ProjectStatus.Failed, ProjectStatus.Cancelled],
        [ProjectStatus.Testing] =
            [ProjectStatus.ExportReady, ProjectStatus.Failed, ProjectStatus.Cancelled],

        // The version that a repair starts from stays available, so a repair that stops leads back to it.
        [ProjectStatus.Repairing] = [ProjectStatus.Building, ProjectStatus.ExportReady],
        [ProjectStatus.ExportReady] =
        [
            ProjectStatus.BlueprintReview, ProjectStatus.Generating, ProjectStatus.Repairing, ProjectStatus.Processing,
        ],
        [ProjectStatus.Failed] =
            [ProjectStatus.Processing, ProjectStatus.BlueprintReview, ProjectStatus.Generating],
        [ProjectStatus.Cancelled] =
            [ProjectStatus.Processing, ProjectStatus.BlueprintReview, ProjectStatus.Generating],
        [ProjectStatus.Archived] = [],
    };

    /// <summary>States where background work owns the project.</summary>
    public static bool IsActive(ProjectStatus status) => status
        is ProjectStatus.Processing
        or ProjectStatus.Generating
        or ProjectStatus.Building
        or ProjectStatus.Testing
        or ProjectStatus.Repairing;

    public static bool CanTransition(ProjectStatus from, ProjectStatus to)
    {
        if (to == ProjectStatus.Archived)
        {
            return from != ProjectStatus.Archived && !IsActive(from);
        }

        return Allowed[from].Contains(to);
    }
}
