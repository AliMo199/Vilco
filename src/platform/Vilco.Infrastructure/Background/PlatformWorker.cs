using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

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
    ILogger<PlatformWorker> logger) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(
    [
        .. Enumerable.Range(0, options.Concurrency).Select(_ => PollAsync(jobs.RunNextAsync, stoppingToken)),
        PollAsync(async token => await outbox.DispatchBatchAsync(token) > 0, stoppingToken),
    ]);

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
}
