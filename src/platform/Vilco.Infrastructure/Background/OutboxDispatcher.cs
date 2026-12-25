using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Vilco.Application.Common;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Background;

/// <summary>Publishes saved events at least once. Consumers must deduplicate by event ID.</summary>
public sealed partial class OutboxDispatcher(
    IServiceScopeFactory scopes,
    IEventPublisher publisher,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    private const int BatchSize = 20;
    private const int ClaimSeconds = 60;

    public async Task<int> DispatchBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<VilcoDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var claimUntil = now.AddSeconds(ClaimSeconds);

        // Pushing NextAttemptAtUtc forward claims the rows without holding locks while publishing.
        var ids = await database.Database.SqlQuery<Guid>($"""
            WITH next AS (
                SELECT TOP ({BatchSize}) *
                FROM OutboxMessages WITH (ROWLOCK, READPAST, UPDLOCK)
                WHERE DispatchedAtUtc IS NULL AND NextAttemptAtUtc <= {now}
                ORDER BY NextAttemptAtUtc, Id
            )
            UPDATE next SET NextAttemptAtUtc = {claimUntil} OUTPUT inserted.Id AS [Value]
            """).ToListAsync(cancellationToken);

        var messages = await database.OutboxMessages
            .Where(message => ids.Contains(message.Id))
            .OrderBy(message => message.OccurredAtUtc)
            .ToListAsync(cancellationToken);
        foreach (var message in messages)
        {
            try
            {
                await publisher.PublishAsync(message, cancellationToken);
                message.MarkDispatched(clock.GetUtcNow().UtcDateTime);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailure(exception, message.Type, message.Id);
                message.MarkFailed(exception.GetType().Name, clock.GetUtcNow().UtcDateTime);
            }

            await database.SaveChangesAsync(cancellationToken);
        }

        return messages.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing event {EventType} {EventId} failed")]
    private partial void LogFailure(Exception exception, string eventType, Guid eventId);
}
