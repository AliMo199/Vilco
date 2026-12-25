using System.Text;
using System.Text.Json.Nodes;
using RabbitMQ.Client;
using Vilco.Domain.Operations;
using Vilco.Infrastructure.Messaging;
using Vilco.Infrastructure.Storage;

namespace Vilco.IntegrationTests;

/// <summary>Needs the compose services. Reported as skipped, not passed, when they are not configured.</summary>
public sealed class ExternalServiceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task S3_storage_round_trips_and_deletes_objects()
    {
        using var storage = new S3ObjectStorage(new S3Options
        {
            ServiceUrl = Setting("VILCO_TEST_S3_URL"),
            AccessKey = Setting("VILCO_TEST_S3_ACCESS_KEY"),
            SecretKey = Setting("VILCO_TEST_S3_SECRET_KEY"),
            Bucket = "vilco-tests",
            CreateBucket = true,
        });
        var key = $"org/test/{Guid.NewGuid():N}";
        var content = Samples.Png(padding: 300_000);

        await storage.CheckAsync(Token);
        Assert.Null(await storage.OpenReadAsync(key, Token));
        await storage.PutAsync(key, new MemoryStream(content), "image/png", Token);
        await using (var stored = await storage.OpenReadAsync(key, Token))
        {
            var copy = new MemoryStream();
            await stored!.CopyToAsync(copy, Token);
            Assert.Equal(content, copy.ToArray());
        }

        await storage.DeleteAsync(key, Token);
        await storage.DeleteAsync(key, Token);
        Assert.Null(await storage.OpenReadAsync(key, Token));
    }

    [Fact]
    public async Task RabbitMq_delivers_the_versioned_event_envelope()
    {
        var uri = Setting("VILCO_TEST_RABBITMQ_URI");
        await using var publisher = new RabbitMqEventPublisher(uri);
        await publisher.CheckAsync(Token);

        var factory = new ConnectionFactory { Uri = new Uri(uri) };
        await using var connection = await factory.CreateConnectionAsync(Token);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: Token);
        var queue = await channel.QueueDeclareAsync(cancellationToken: Token);
        await channel.QueueBindAsync(
            queue.QueueName,
            RabbitMqEventPublisher.ExchangeName,
            "TestEvent",
            cancellationToken: Token);

        var message = new OutboxMessage
        {
            Type = "TestEvent",
            OccurredAtUtc = DateTime.UtcNow,
            CorrelationId = "correlation-1",
            ProjectId = Guid.NewGuid(),
            PayloadJson = "{\"assetId\":\"a1\"}",
        };
        await publisher.PublishAsync(message, Token);

        BasicGetResult? delivery = null;
        for (var attempt = 0; attempt < 50 && delivery is null; attempt++)
        {
            delivery = await channel.BasicGetAsync(queue.QueueName, autoAck: true, Token);
            await Task.Delay(50, Token);
        }

        Assert.NotNull(delivery);
        Assert.True(delivery.BasicProperties.Persistent);
        var envelope = JsonNode.Parse(Encoding.UTF8.GetString(delivery.Body.Span))!;
        Assert.Equal(message.Id.ToString(), envelope["eventId"]!.ToString());
        Assert.Equal(1, envelope["schemaVersion"]!.GetValue<int>());
        Assert.Equal("a1", envelope["data"]!["assetId"]!.ToString());
    }

    private static string Setting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrEmpty(value), $"{name} is not set. Run node scripts/test-services.mjs.");
        return value!;
    }
}
