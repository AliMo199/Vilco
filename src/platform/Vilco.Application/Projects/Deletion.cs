using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Jobs;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;
using Vilco.Domain.Projects;

namespace Vilco.Application.Projects;

public sealed record DeleteRequest(string? Name);

/// <summary>
/// Deletes projects and organizations. Both disappear at once, and jobs then remove files and rows. An empty row stays,
/// so that audit and cost records keep their meaning.
/// </summary>
public sealed class DeletionService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IRequestContext request,
    TimeProvider clock)
{
    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task DeleteProjectAsync(Guid projectId, DeleteRequest input, CancellationToken cancellationToken)
    {
        var project = await access.RequireProjectAsync(projectId, OrganizationRole.Admin, cancellationToken);
        RequireName(input, project.Name);
        await MarkAsync(project, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteOrganizationAsync(
        Guid organizationId,
        DeleteRequest input,
        CancellationToken cancellationToken)
    {
        await access.RequireOrganizationAsync(organizationId, OrganizationRole.Owner, cancellationToken);
        var organization = await database.Organizations
            .Include(candidate => candidate.Members)
            .FirstAsync(candidate => candidate.Id == organizationId, cancellationToken);
        RequireName(input, organization.Name);
        await MarkAsync(organization, cancellationToken);
        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Removes a person from every organization and deletes those where nobody else is left. The caller saves, so that
    /// this and the end of the account happen together.
    /// </summary>
    public async Task LeaveAllAsync(Guid userId, CancellationToken cancellationToken)
    {
        var organizations = await database.Organizations
            .Include(organization => organization.Members)
            .Where(organization => organization.Members.Any(member => member.UserId == userId))
            .ToListAsync(cancellationToken);
        foreach (var organization in organizations)
        {
            if (organization.Members.Count == 1)
            {
                await MarkAsync(organization, cancellationToken);
            }
            else if (organization.Members.All(member => member.UserId == userId || member.Role != OrganizationRole.Owner)
                && organization.Members.Any(member => member.UserId == userId && member.Role == OrganizationRole.Owner))
            {
                throw new ConflictException(
                    "last_owner",
                    $"You are the only owner of {organization.Name}. Make someone else an owner, or delete the organization first.");
            }
            else
            {
                organization.Leave(userId, NowUtc);
                activity.Audit("member.left", "user", userId, organization.Id);
            }
        }
    }

    private static void RequireName(DeleteRequest input, string name)
    {
        if (!string.Equals(input.Name?.Trim(), name, StringComparison.Ordinal))
        {
            throw new RequestInvalidException("name", "Type the exact name to confirm.");
        }
    }

    private async Task MarkAsync(Organization organization, CancellationToken cancellationToken)
    {
        var projects = await database.Projects
            .Where(project => project.OrganizationId == organization.Id)
            .ToListAsync(cancellationToken);
        foreach (var project in projects)
        {
            await MarkAsync(project, cancellationToken);
        }

        database.AiConnections.RemoveRange(await database.AiConnections
            .Where(connection => connection.OrganizationId == organization.Id)
            .ToListAsync(cancellationToken));
        organization.MarkDeleted(NowUtc);
        activity.Audit("organization.deleted", "organization", organization.Id, organization.Id);
    }

    private async Task MarkAsync(Project project, CancellationToken cancellationToken)
    {
        project.MarkDeleted(NowUtc);

        // Work that has not started never will. The purge waits for work that is running.
        var jobs = await database.Jobs
            .Where(job => job.ProjectId == project.Id
                && (job.Status == JobStatus.Queued || job.Status == JobStatus.Running))
            .ToListAsync(cancellationToken);
        jobs.ForEach(job => job.RequestCancellation(NowUtc));
        database.Jobs.Add(PurgeProjectHandler.CreateJob(project.Id, request.CorrelationId, NowUtc));
        activity.Audit("project.deleted", "project", project.Id, project.OrganizationId, project.Id);
    }
}

/// <summary>
/// Removes everything a deleted project held. Files go before rows, so a crash never leaves files that nothing points to.
/// Rows go directly instead of together with the job's result. That is safe, because every step can be repeated.
/// </summary>
public sealed class PurgeProjectHandler(IVilcoDbContext database, IObjectStorage storage, TimeProvider clock) : IJobHandler
{
    public string JobType => JobTypes.PurgeProject;

    public TimeSpan Timeout => TimeSpan.FromMinutes(10);

    public static PlatformJob CreateJob(Guid projectId, string correlationId, DateTime nowUtc) => PlatformJob.Create(
        projectId,
        JobTypes.PurgeProject,
        projectId,
        $"{JobTypes.PurgeProject}:{projectId:N}:{Guid.NewGuid():N}",
        correlationId,
        nowUtc,
        maxAttempts: 10);

    public async Task ExecuteAsync(PlatformJob job, CancellationToken cancellationToken)
    {
        var project = await database.Projects.IgnoreQueryFilters()
            .FirstAsync(candidate => candidate.Id == job.SubjectId, cancellationToken);
        if (project.DeletedAtUtc is null)
        {
            throw new PermanentJobException("not_deleted", "This project was not deleted.");
        }

        if (await database.Jobs.AnyAsync(
            other => other.ProjectId == project.Id && other.Id != job.Id && other.Status == JobStatus.Running,
            cancellationToken))
        {
            throw new JobNotReadyException();
        }

        await storage.DeletePrefixAsync(
            $"org/{project.OrganizationId:N}/project/{project.Id:N}/",
            cancellationToken);
        await DeleteRowsAsync(project.Id, cancellationToken);
        project.MarkPurged(clock.GetUtcNow().UtcDateTime);
    }

    public Task OnAbandonedAsync(PlatformJob job, CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task DeleteRowsAsync(Guid projectId, CancellationToken token)
    {
        await database.CodeChanges.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
        await database.CodeVersions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);

        // Checks, pictures and quality issues go with their generation, and elements with their screen.
        await database.Generations.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
        var blueprints = database.Blueprints.Where(row => row.ProjectId == projectId).Select(row => row.Id);
        await database.BlueprintVersions.Where(row => blueprints.Contains(row.BlueprintId)).ExecuteDeleteAsync(token);
        await database.Blueprints.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);

        var requirements = database.Requirements.Where(row => row.ProjectId == projectId).Select(row => row.Id);
        await database.RequirementDecisions
            .Where(row => requirements.Contains(row.RequirementId))
            .ExecuteDeleteAsync(token);
        await database.Requirements.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
        await database.RequirementQuestions.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);

        var runs = database.AnalysisRuns.Where(row => row.ProjectId == projectId).Select(row => row.Id);
        await database.ScreenLinks.Where(row => runs.Contains(row.RunId)).ExecuteDeleteAsync(token);
        await database.DesignTokens.Where(row => runs.Contains(row.RunId)).ExecuteDeleteAsync(token);
        await database.AnalysisArtifacts.Where(row => runs.Contains(row.RunId)).ExecuteDeleteAsync(token);
        await database.DesignScreens.Where(row => runs.Contains(row.RunId)).ExecuteDeleteAsync(token);
        await database.AnalysisRuns.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);

        var assets = database.DesignAssets.Where(row => row.ProjectId == projectId).Select(row => row.Id);
        await database.AssetVariants.Where(row => assets.Contains(row.AssetId)).ExecuteDeleteAsync(token);
        await database.DesignAssets.Where(row => row.ProjectId == projectId).ExecuteDeleteAsync(token);
    }
}
