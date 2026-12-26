using System.Text;
using System.Text.Json.Nodes;
using RabbitMQ.Client;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.DesignAssets;
using Vilco.Domain.Operations;
using Vilco.Infrastructure.Analysis;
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
        using var storage = CreateStorage();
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
    public async Task S3_storage_deletes_everything_under_one_prefix_only()
    {
        using var storage = CreateStorage();
        var (deleted, kept) = ($"org/{Guid.NewGuid():N}/project/a/", $"org/{Guid.NewGuid():N}/project/a/");
        foreach (var key in new[] { $"{deleted}1", $"{deleted}deep/2", $"{kept}1" })
        {
            await storage.PutAsync(key, new MemoryStream([1]), "text/plain", Token);
        }

        await storage.DeletePrefixAsync(deleted, Token);
        await storage.DeletePrefixAsync(deleted, Token);
        Assert.Null(await storage.OpenReadAsync($"{deleted}1", Token));
        Assert.Null(await storage.OpenReadAsync($"{deleted}deep/2", Token));
        await using (var other = await storage.OpenReadAsync($"{kept}1", Token))
        {
            Assert.NotNull(other);
        }

        await storage.DeletePrefixAsync(kept, Token);
        await Assert.ThrowsAsync<ArgumentException>(() => storage.DeletePrefixAsync("org/", Token));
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

    [Fact]
    public async Task Python_services_match_the_contracts()
    {
        using var client = new HttpClient { BaseAddress = new Uri(Setting("VILCO_TEST_DESIGN_URL")) };
        client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, Setting("VILCO_TEST_SERVICE_KEY"));
        var processor = new DesignProcessorClient(client);

        var image = await processor.NormalizeAsync(new MemoryStream(Samples.DrawnPng(400, 300)), Token);
        Assert.Equal((400, 300), (image.Width, image.Height));
        Assert.Equal("image/png", ImageInspector.Inspect(new MemoryStream(image.NormalizedPng))!.MediaType);
        Assert.Equal("image/webp", ImageInspector.Inspect(new MemoryStream(image.ThumbnailWebp))!.MediaType);

        var observation = await processor.ObserveAsync(new MemoryStream(image.NormalizedPng), Token);
        Assert.Contains(observation.Observations.Regions, region => region.Fill == "#1f4fd8");
        Assert.NotEmpty(observation.LocalAnalysis.Elements);
        Assert.Empty(AnalysisRules.FindProblems(observation.LocalAnalysis));

        var screenId = Guid.NewGuid();
        var comparison = await processor.CompareAsync(
            [new CrossScreenInput(screenId, observation.Observations, observation.LocalAnalysis)],
            Token);
        Assert.Contains(comparison.Tokens, token => token is { Name: "accent", Value: "#1f4fd8" });

        var page = await processor.ComparePageAsync(
            image.NormalizedPng,
            image.NormalizedPng,
            400,
            [new ExpectedElement("box", "card", "Box", null, new(0.25, 1 / 3.0, 0.5, 1 / 6.0))],
            Token);
        Assert.Equal((1.0, 1, 1), (page.Similarity, page.FoundCount, page.ExpectedCount));
        Assert.Equal("image/png", ImageInspector.Inspect(new MemoryStream(page.DifferencePng))!.MediaType);

        // A valid header with no image behind it.
        await Assert.ThrowsAsync<UndecodableImageException>(
            () => processor.NormalizeAsync(new MemoryStream(Samples.Png()), Token));
    }

    [Fact]
    public async Task Ai_orchestrator_matches_the_contract_and_explains_problems()
    {
        using var client = new HttpClient { BaseAddress = new Uri(Setting("VILCO_TEST_AI_URL")) };
        var orchestrator = new AiOrchestratorClient(client);
        var metadata = new AiConnectionData("compatible", "http://169.254.169.254/v1", "key", "m", 1.5m, 2);
        await Assert.ThrowsAsync<HttpRequestException>(() => orchestrator.TestAsync(metadata, Token));
        client.DefaultRequestHeaders.Add(ServiceClient.KeyHeader, Setting("VILCO_TEST_SERVICE_KEY"));

        Assert.Equal("address_not_allowed", (await orchestrator.TestAsync(metadata, Token)).FailureCode);
        Assert.Equal("address_not_allowed", (await orchestrator.ListModelsAsync(metadata, Token)).FailureCode);
        var openAi = metadata with { Kind = "openai", BaseUrl = null, ApiKey = null };
        Assert.Equal("key_missing", (await orchestrator.TestAsync(openAi, Token)).FailureCode);
        var analysis = await orchestrator.AnalyzeScreenAsync(
            openAi,
            Samples.DrawnPng(40, 30),
            new ScreenObservations("1.0", 40, 30, [], [], []),
            Token);
        Assert.Equal((null, "ai_rejected"), (analysis.Analysis, analysis.FailureCode));
    }

    private static S3ObjectStorage CreateStorage() => new S3ObjectStorage(new S3Options
    {
        ServiceUrl = Setting("VILCO_TEST_S3_URL"),
        AccessKey = Setting("VILCO_TEST_S3_ACCESS_KEY"),
        SecretKey = Setting("VILCO_TEST_S3_SECRET_KEY"),
        Bucket = "vilco-tests",
        CreateBucket = true,
    });

    private static string Setting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrEmpty(value), $"{name} is not set. Run node scripts/test-services.mjs.");
        return value!;
    }
}
