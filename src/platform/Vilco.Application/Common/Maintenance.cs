using Microsoft.EntityFrameworkCore;
using Vilco.Application.Jobs;
using Vilco.Application.Projects;
using Vilco.Domain.Jobs;

namespace Vilco.Application.Common;

/// <summary>How long technical records are kept. Content stays until someone deletes it.</summary>
public sealed record RetentionOptions
{
    public int PublishedEventDays { get; init; } = 7;

    public int FinishedJobDays { get; init; } = 30;

    public int AuditDays { get; init; } = 365;
}

public sealed record MaintenanceResult(int Events, int Jobs, int AuditEntries, int RestartedPurges);

/// <summary>Removes old technical records and restarts deletions that did not finish. Safe to run more than once.</summary>
public sealed class MaintenanceService(IVilcoDbContext database, RetentionOptions retention, TimeProvider clock)
{
    private const int BatchSize = 2000;

    public async Task<MaintenanceResult> RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var eventsBefore = now.AddDays(-retention.PublishedEventDays);
        var jobsBefore = now.AddDays(-retention.FinishedJobDays);
        var auditBefore = now.AddDays(-retention.AuditDays);
        var events = await DeleteAsync(
            database.OutboxMessages.Where(message => message.DispatchedAtUtc < eventsBefore),
            cancellationToken);
        var jobs = await DeleteAsync(
            database.Jobs.Where(job => job.CompletedAtUtc < jobsBefore
                && (job.Status == JobStatus.Succeeded || job.Status == JobStatus.Failed || job.Status == JobStatus.Cancelled)),
            cancellationToken);
        var audit = await DeleteAsync(
            database.AuditEvents.Where(entry => entry.OccurredAtUtc < auditBefore),
            cancellationToken);
        return new MaintenanceResult(events, jobs, audit, await RestartPurgesAsync(now, cancellationToken));
    }

    // Small batches, so that nobody waits for a long lock.
    private static async Task<int> DeleteAsync<T>(IQueryable<T> rows, CancellationToken cancellationToken)
        where T : class
    {
        var total = 0;
        int deleted;
        do
        {
            deleted = await rows.Take(BatchSize).ExecuteDeleteAsync(cancellationToken);
            total += deleted;
        }
        while (deleted == BatchSize);
        return total;
    }

    /// <summary>
    /// Finds projects whose purge gave up, and those where an upload finished just after the project was deleted.
    /// </summary>
    private async Task<int> RestartPurgesAsync(DateTime now, CancellationToken cancellationToken)
    {
        var projectIds = await database.Projects.IgnoreQueryFilters()
            .Where(project => project.DeletedAtUtc != null
                && (project.PurgedAtUtc == null
                    || database.DesignAssets.Any(asset => asset.ProjectId == project.Id)
                    || database.CodeVersions.Any(version => version.ProjectId == project.Id))
                && !database.Jobs.Any(job => job.ProjectId == project.Id
                    && job.Type == JobTypes.PurgeProject
                    && (job.Status == JobStatus.Queued || job.Status == JobStatus.Running)))
            .Select(project => project.Id)
            .Take(100)
            .ToListAsync(cancellationToken);
        foreach (var projectId in projectIds)
        {
            database.Jobs.Add(PurgeProjectHandler.CreateJob(projectId, "maintenance", now));
        }

        await database.SaveChangesAsync(cancellationToken);
        return projectIds.Count;
    }
}
