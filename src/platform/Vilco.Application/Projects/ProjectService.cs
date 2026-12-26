using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Usage;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Projects;

public sealed record ProjectDto(
    Guid Id,
    Guid OrganizationId,
    string Name,
    string Description,
    ProjectStatus Status,
    ProjectKind Kind,
    GenerationScope GenerationScope,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? ArchivedAtUtc,
    string RowVersion);

public sealed record CreateProjectRequest(
    Guid OrganizationId,
    string? Name,
    string? Description,
    GenerationScope GenerationScope = GenerationScope.Fullstack,
    ProjectKind Kind = ProjectKind.Design);

public sealed record UpdateProjectRequest(
    string? Name,
    string? Description,
    GenerationScope GenerationScope,
    string? RowVersion);

public sealed record ActivityDto(
    Guid Id,
    string Action,
    string ResourceType,
    Guid ResourceId,
    string? ActorName,
    DateTime OccurredAtUtc);

public sealed class ProjectService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    IUserDirectory users,
    UsageService usage,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<Page<ProjectDto>> ListAsync(
        Guid? organizationId,
        bool includeArchived,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var userId = request.UserId;
        var query = database.Projects.AsNoTracking().Where(project =>
            database.Organizations.Any(organization =>
                organization.Id == project.OrganizationId
                && organization.Members.Any(member => member.UserId == userId)));
        if (organizationId is { } filter)
        {
            query = query.Where(project => project.OrganizationId == filter);
        }

        if (!includeArchived)
        {
            query = query.Where(project => project.Status != ProjectStatus.Archived);
        }

        var page = await query
            .OrderByDescending(project => project.UpdatedAtUtc)
            .ThenBy(project => project.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        return new Page<ProjectDto>([.. page.Items.Select(ToDto)], page.PageNumber, page.PageSize, page.TotalCount);
    }

    public async Task<ProjectDto> GetAsync(Guid projectId, CancellationToken cancellationToken) =>
        ToDto(await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken));

    public async Task<ProjectDto> CreateAsync(CreateProjectRequest input, CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(input.OrganizationId, OrganizationRole.Member, cancellationToken);
        var project = Project.Create(
            input.OrganizationId,
            request.UserId,
            Validate.RequiredText(input.Name, "name", Project.NameMaxLength),
            Validate.OptionalText(input.Description, "description", Project.DescriptionMaxLength),
            Validate.DefinedEnum(input.GenerationScope, "generationScope"),
            NowUtc,
            Validate.DefinedEnum(input.Kind, "kind"));
        await usage.ReserveProjectAsync(input.OrganizationId, cancellationToken);
        database.Projects.Add(project);
        activity.Audit("project.created", "project", project.Id, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(project);
    }

    public async Task<ProjectDto> UpdateAsync(
        Guid projectId,
        UpdateProjectRequest input,
        CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Member, cancellationToken);
        if (!string.Equals(input.RowVersion, Convert.ToBase64String(project.RowVersion), StringComparison.Ordinal))
        {
            throw new ConflictException("stale_version", "Someone else changed this project. Reload and try again.");
        }

        project.Update(
            Validate.RequiredText(input.Name, "name", Project.NameMaxLength),
            Validate.OptionalText(input.Description, "description", Project.DescriptionMaxLength),
            Validate.DefinedEnum(input.GenerationScope, "generationScope"),
            NowUtc);
        activity.Audit("project.updated", "project", project.Id, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(project);
    }

    public async Task<ProjectDto> ArchiveAsync(Guid projectId, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Admin, cancellationToken);
        project.TransitionTo(ProjectStatus.Archived, NowUtc);
        activity.Audit("project.archived", "project", project.Id, project.OrganizationId, project.Id);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(project);
    }

    public async Task<Page<ActivityDto>> ListActivityAsync(
        Guid projectId,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var page = await database.AuditEvents.AsNoTracking()
            .Where(entry => entry.ProjectId == projectId)
            .OrderByDescending(entry => entry.OccurredAtUtc)
            .ThenBy(entry => entry.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        Guid[] actorIds = [.. page.Items.Select(entry => entry.ActorUserId).OfType<Guid>().Distinct()];
        var actors = await users.GetAsync(actorIds, cancellationToken);
        return new Page<ActivityDto>(
            [.. page.Items.Select(entry => new ActivityDto(
                entry.Id,
                entry.Action,
                entry.ResourceType,
                entry.ResourceId,
                entry.ActorUserId is { } actorId ? actors.GetValueOrDefault(actorId)?.DisplayName : null,
                entry.OccurredAtUtc))],
            page.PageNumber,
            page.PageSize,
            page.TotalCount);
    }

    private static ProjectDto ToDto(Project project) => new(
        project.Id,
        project.OrganizationId,
        project.Name,
        project.Description,
        project.Status,
        project.Kind,
        project.GenerationScope,
        project.CreatedAtUtc,
        project.UpdatedAtUtc,
        project.ArchivedAtUtc,
        Convert.ToBase64String(project.RowVersion));
}
