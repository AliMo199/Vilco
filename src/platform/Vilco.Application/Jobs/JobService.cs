using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Domain.Jobs;
using Vilco.Domain.Organizations;

namespace Vilco.Application.Jobs;

public sealed record JobDto(
    Guid Id,
    Guid ProjectId,
    string Type,
    Guid SubjectId,
    JobStatus Status,
    int AttemptCount,
    int MaxAttempts,
    bool CancellationRequested,
    string? FailureCode,
    string? FailureSummary,
    DateTime CreatedAtUtc,
    DateTime? CompletedAtUtc);

public sealed class JobService(
    IVilcoDbContext database,
    AccessControl access,
    ActivityRecorder activity,
    IEnumerable<IJobHandler> handlers,
    TimeProvider clock)
{
    public async Task<Page<JobDto>> ListAsync(
        Guid projectId,
        int pageNumber,
        int pageSize,
        CancellationToken cancellationToken)
    {
        await access.RequireProjectAsync(projectId, OrganizationRole.Viewer, cancellationToken);
        var page = await database.Jobs.AsNoTracking()
            .Where(job => job.ProjectId == projectId)
            .OrderByDescending(job => job.CreatedAtUtc)
            .ThenBy(job => job.Id)
            .ToPageAsync(pageNumber, pageSize, cancellationToken);
        return new Page<JobDto>([.. page.Items.Select(ToDto)], page.PageNumber, page.PageSize, page.TotalCount);
    }

    public async Task<JobDto> GetAsync(Guid jobId, CancellationToken cancellationToken) =>
        ToDto((await FindAsync(jobId, OrganizationRole.Viewer, cancellationToken)).Job);

    public async Task<JobDto> CancelAsync(Guid jobId, CancellationToken cancellationToken)
    {
        var (job, organizationId) = await FindAsync(jobId, OrganizationRole.Member, cancellationToken);
        if (job.Type is not (JobTypes.VerifyAsset or JobTypes.AnalyzeScreen))
        {
            throw new ConflictException("not_cancellable", "This job cannot be cancelled on its own.");
        }

        job.RequestCancellation(clock.GetUtcNow().UtcDateTime);
        if (job.IsTerminal)
        {
            await handlers.Single(handler => handler.JobType == job.Type).OnAbandonedAsync(job, cancellationToken);
        }

        activity.Audit("job.cancel_requested", "job", job.Id, organizationId, job.ProjectId);
        await database.SaveChangesAsync(cancellationToken);
        return ToDto(job);
    }

    private async Task<(PlatformJob Job, Guid OrganizationId)> FindAsync(
        Guid jobId,
        OrganizationRole minimumRole,
        CancellationToken cancellationToken)
    {
        var job = await database.Jobs.FirstOrDefaultAsync(candidate => candidate.Id == jobId, cancellationToken)
            ?? throw new ResourceNotFoundException("Job");
        try
        {
            var project = await access.RequireProjectAsync(job.ProjectId, minimumRole, cancellationToken);
            return (job, project.OrganizationId);
        }
        catch (ResourceNotFoundException)
        {
            // Same answer as an unknown job ID.
            throw new ResourceNotFoundException("Job");
        }
    }

    private static JobDto ToDto(PlatformJob job) => new(
        job.Id,
        job.ProjectId,
        job.Type,
        job.SubjectId,
        job.Status,
        job.AttemptCount,
        job.MaxAttempts,
        job.CancellationRequestedAtUtc is not null,
        job.FailureCode,
        job.FailureSummary,
        job.CreatedAtUtc,
        job.CompletedAtUtc);
}
