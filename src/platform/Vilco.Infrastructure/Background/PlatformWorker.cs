using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Vilco.Application.Common;
using Vilco.Infrastructure.Observability;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Background;

public sealed record WorkerOptions
{
    public bool Enabled { get; init; } = true;

    public int PollIntervalMilliseconds { get; init; } = 1000;

    public int Concurrency { get; init; } = 4;
}

/// <summary>
/// Runs trusted platform jobs only. Generated code must never run here: it belongs to the
/// separately deployed execution service.
/// </summary>
public sealed partial class PlatformWorker(
    JobRunner jobs,
    OutboxDispatcher outbox,
    WorkerOptions options,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<PlatformWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
    [
        .. Enumerable.Range(0, options.Concurrency).Select(_ => PollAsync(jobs.RunNextAsync, stoppingToken)),
        PollAsync(async token => await outbox.DispatchBatchAsync(token) > 0, stoppingToken),
        RepeatAsync(TimeSpan.FromSeconds(30), MeasureAsync, stoppingToken),
        RepeatAsync(TimeSpan.FromHours(1), MaintainAsync, stoppingToken),
    ]);

    private async Task MeasureAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await Telemetry.MeasureBacklogAsync(
            scope.ServiceProvider.GetRequiredService<VilcoDbContext>(),
            clock.GetUtcNow().UtcDateTime,
            cancellationToken);
    }

    private async Task MaintainAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        LogMaintained(await scope.ServiceProvider.GetRequiredService<MaintenanceService>().RunAsync(cancellationToken));
    }

    private async Task RepeatAsync(TimeSpan interval, Func<CancellationToken, Task> runAsync, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await runAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogPollFailed(exception);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await Task.Delay(interval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task PollAsync(Func<CancellationToken, Task<bool>> runAsync, CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(options.PollIntervalMilliseconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            var foundWork = false;
            try
            {
                foundWork = await runAsync(stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                LogPollFailed(exception);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!foundWork)
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Background polling failed")]
    private partial void LogPollFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Maintenance finished: {Result}")]
    private partial void LogMaintained(MaintenanceResult result);
}
