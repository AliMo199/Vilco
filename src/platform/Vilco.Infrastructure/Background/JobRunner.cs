using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vilco.Application.Jobs;
using Vilco.Domain.Generation;
using Vilco.Domain.Jobs;
using Vilco.Infrastructure.Observability;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Background;

/// <summary>
/// Claims one job at a time through a lease. A crashed worker's lease expires and another worker
/// takes over. RowVersion stops a worker that lost its lease from saving results.
/// </summary>
public sealed partial class JobRunner(IServiceScopeFactory scopes, TimeProvider clock, ILogger<JobRunner> logger)
{
    // Longer than every handler's timeout, so a running handler never outlives its lease.
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(16);

    private static readonly TimeSpan NotReadyDelay = TimeSpan.FromSeconds(1);

    private readonly string _owner = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    /// <summary>Returns false when no job is due.</summary>
    public async Task<bool> RunNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<VilcoDbContext>();
        if (await ClaimAsync(database, cancellationToken) is not { } jobId)
        {
            return false;
        }

        var job = await database.Jobs.FirstAsync(candidate => candidate.Id == jobId, cancellationToken);
        using var trace = Telemetry.Source.StartActivity($"job {job.Type}");
        trace?.SetTag("vilco.job_id", job.Id).SetTag("vilco.correlation_id", job.CorrelationId);
        using var logScope = logger.BeginScope(new Dictionary<string, object>
        {
            ["JobId"] = job.Id,
            ["CorrelationId"] = job.CorrelationId,
        });
        var handler = scope.ServiceProvider.GetServices<IJobHandler>()
            .SingleOrDefault(candidate => candidate.JobType == job.Type);

        try
        {
            if (handler is null)
            {
                throw new PermanentJobException("unknown_type", "No worker supports this job type.");
            }

            if (job.CancellationRequestedAtUtc is null)
            {
                if (job.AttemptCount > job.MaxAttempts)
                {
                    throw new PermanentJobException("attempts_exhausted", "The job stopped responding repeatedly.");
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(handler.Timeout);
                await handler.ExecuteAsync(job, timeout.Token);
                job.Succeed(NowUtc);
            }
            else
            {
                job.Cancel(NowUtc);
                await handler.OnAbandonedAsync(job, cancellationToken);
            }

            await SaveAsync(database, job, cancellationToken);
            LogFinished(job.Type, job.Status);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(database, handler, jobId, exception, cancellationToken);
        }

        return true;
    }

    private async Task<Guid?> ClaimAsync(VilcoDbContext database, CancellationToken cancellationToken)
    {
        var now = NowUtc;
        var leaseUntil = now + LeaseDuration;
        var claimed = await database.Database.SqlQuery<Guid>($"""
            WITH next AS (
                SELECT TOP (1) *
                FROM PlatformJobs WITH (ROWLOCK, READPAST, UPDLOCK)
                WHERE (Status = 'Queued' AND AvailableAtUtc <= {now})
                   OR (Status = 'Running' AND LeaseExpiresAtUtc < {now})
                ORDER BY AvailableAtUtc, Id
            )
            UPDATE next
            SET Status = 'Running',
                AttemptCount = AttemptCount + 1,
                LeaseOwner = {_owner},
                LeaseExpiresAtUtc = {leaseUntil},
                StartedAtUtc = COALESCE(StartedAtUtc, {now})
            OUTPUT inserted.Id AS [Value]
            """).ToListAsync(cancellationToken);
        return claimed.Count == 0 ? null : claimed[0];
    }

    private async Task RecordFailureAsync(
        VilcoDbContext database,
        IJobHandler? handler,
        Guid jobId,
        Exception exception,
        CancellationToken cancellationToken)
    {
        // Discard whatever the failed attempt changed.
        database.ChangeTracker.Clear();
        var job = await database.Jobs.FirstAsync(candidate => candidate.Id == jobId, cancellationToken);
        if (job.Status != JobStatus.Running || job.LeaseOwner != _owner)
        {
            LogLeaseLost(job.Type);
            return;
        }

        var retrying = false;
        if (job.CancellationRequestedAtUtc is not null)
        {
            job.Cancel(NowUtc);
        }
        else if (exception is JobNotReadyException)
        {
            job.Defer(NotReadyDelay, NowUtc);
            retrying = true;
        }
        else if (exception is PermanentJobException permanent)
        {
            LogFailed(exception, job.Type, job.AttemptCount);
            job.Fail(permanent.Code, permanent.Message, NowUtc);
        }
        else
        {
            LogFailed(exception, job.Type, job.AttemptCount);
            var known = exception as TransientJobException;
            retrying = job.RetryOrFail(
                known?.Code ?? "worker_error",
                known?.Message ?? "The operation failed unexpectedly.",
                RetryDelay(job.AttemptCount),
                NowUtc);
        }

        if (!retrying && handler is not null)
        {
            await handler.OnAbandonedAsync(job, cancellationToken);
        }

        await SaveAsync(database, job, cancellationToken);
    }

    private static async Task SaveAsync(VilcoDbContext database, PlatformJob job, CancellationToken cancellationToken)
    {
        var generations = database.ChangeTracker.Entries<ProjectGeneration>()
            .Where(entry => entry.Property(generation => generation.Status).IsModified)
            .Select(entry => entry.Entity.Status)
            .ToList();
        await database.SaveChangesAsync(cancellationToken);
        generations.ForEach(Telemetry.GenerationFinished);
        if (job is { IsTerminal: true, CompletedAtUtc: { } completed })
        {
            Telemetry.JobFinished(job.Type, job.Status, completed - (job.StartedAtUtc ?? completed));
        }
    }

    private static TimeSpan RetryDelay(int attempt)
    {
        var baseSeconds = Math.Min(300, 2 * Math.Pow(2, Math.Min(attempt, 8)));
        return TimeSpan.FromSeconds(baseSeconds * (0.75 + (Random.Shared.NextDouble() * 0.5)));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Job {JobType} finished as {JobStatus}")]
    private partial void LogFinished(string jobType, JobStatus jobStatus);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobType} attempt {Attempt} failed")]
    private partial void LogFailed(Exception exception, string jobType, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Job {JobType} is no longer held by this worker")]
    private partial void LogLeaseLost(string jobType);
}
