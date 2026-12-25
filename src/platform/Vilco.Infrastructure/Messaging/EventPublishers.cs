using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Vilco.Application.Common;
using Vilco.Domain.Operations;

namespace Vilco.Infrastructure.Messaging;

/// <summary>Development fallback without a broker. Events are acknowledged and logged by type only.</summary>
public sealed partial class LoggingEventPublisher(ILogger<LoggingEventPublisher> logger) : IEventPublisher
{
    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        LogEvent(message.Type, message.Id);
        return Task.CompletedTask;
    }

    public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Event {EventType} {EventId} (no broker configured)")]
    private partial void LogEvent(string eventType, Guid eventId);
}

public sealed class RabbitMqEventPublisher(string uri) : IEventPublisher, IAsyncDisposable
{
    public const string ExchangeName = "vilco.events";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;
    private IChannel? _channel;

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        // Channels are not safe for concurrent publishing.
        await _lock.WaitAsync(cancellationToken);
        try
        {
            var channel = await GetChannelAsync(cancellationToken);
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                MessageId = message.Id.ToString(),
                CorrelationId = message.CorrelationId,
                Type = message.Type,
            };

            // With confirmation tracking, this completes only after the broker accepts the message.
            await channel.BasicPublishAsync(
                ExchangeName,
                message.Type,
                mandatory: false,
                properties,
                EventEnvelope.Serialize(message),
                cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            await GetChannelAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        _lock.Dispose();
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true })
        {
            return _channel;
        }

        await CloseAsync();
        var factory = new ConnectionFactory { Uri = new Uri(uri), ClientProvidedName = "vilco-api" };
        _connection = await factory.CreateConnectionAsync(cancellationToken);
        _channel = await _connection.CreateChannelAsync(
            new CreateChannelOptions(
                publisherConfirmationsEnabled: true,
                publisherConfirmationTrackingEnabled: true),
            cancellationToken);
        await _channel.ExchangeDeclareAsync(
            ExchangeName,
            ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);
        return _channel;
    }

    private async Task CloseAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}

public static class EventEnvelope
{
    public static byte[] Serialize(OutboxMessage message) => JsonSerializer.SerializeToUtf8Bytes(
        new
        {
            EventId = message.Id,
            message.Type,
            message.SchemaVersion,
            message.OccurredAtUtc,
            message.CorrelationId,
            message.ProjectId,
            message.JobId,
            Producer = "vilco-api",
            Data = JsonNode.Parse(message.PayloadJson),
        },
        JsonSerializerOptions.Web);
}
