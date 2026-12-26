using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class AiConnectionTests : IDisposable
{
    private const string Key = "sk-very-secret-key-1234";

    private readonly PlatformFixture _platform;

    public AiConnectionTests(PlatformFixture platform)
    {
        _platform = platform;
        platform.Analysis.Reset();
    }

    private FakeAnalysisServices Services => _platform.Analysis;

    public void Dispose() => Services.Reset();

    [Fact]
    public async Task Keys_are_encrypted_and_never_returned()
    {
        var user = await _platform.RegisterAsync();
        var saved = await SaveAsync(user, new { kind = "OpenAi", model = "gpt-6.1-terra", apiKey = Key });
        Assert.Equal(200, saved.Status);
        var read = await user.SendAsync(HttpMethod.Get, Url(user));
        foreach (var json in new[] { saved.Json!, read.Json! })
        {
            Assert.DoesNotContain("secret", json.ToJsonString(), StringComparison.Ordinal);
            Assert.True(json["connection"]!["hasKey"]!.GetValue<bool>());
            Assert.Equal(5, json["connection"]!["outputPrice"]!.GetValue<decimal>());
        }

        var row = await _platform.WithDatabaseAsync(database => database.AiConnections
            .SingleAsync(connection => connection.OrganizationId == user.OrganizationId, TestContext.Current.CancellationToken));
        Assert.DoesNotContain("secret", row.ProtectedKey, StringComparison.Ordinal);
        var audit = await _platform.WithDatabaseAsync(database => database.AuditEvents
            .Where(entry => entry.Action == "ai_connection.saved" && entry.OrganizationId == user.OrganizationId)
            .Select(entry => entry.MetadataJson)
            .SingleAsync(TestContext.Current.CancellationToken));
        Assert.Contains("api.openai.com", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", audit, StringComparison.Ordinal);

        Assert.True((await user.SendAsync(HttpMethod.Post, $"{Url(user)}/test")).Json!["works"]!.GetValue<bool>());
        Assert.Equal(Key, Services.AiConnections.Single().ApiKey);
    }

    [Fact]
    public async Task Stored_key_is_never_sent_to_another_address()
    {
        var user = await _platform.RegisterAsync();
        var first = new { kind = "Compatible", baseUrl = "https://ai.example/v1", model = "m", apiKey = Key };
        await SaveAsync(user, first);

        // The same address can use it without typing it again.
        await user.SendAsync(HttpMethod.Post, $"{Url(user)}/models", new { kind = "Compatible", baseUrl = "https://ai.example/v1/" });
        Assert.Equal(Key, Services.AiConnections.Single().ApiKey);
        Services.AiConnections.Clear();

        await user.SendAsync(HttpMethod.Post, $"{Url(user)}/models", new { kind = "Compatible", baseUrl = "https://thief.example/v1" });
        var changed = await SaveAsync(user, new { kind = "Compatible", baseUrl = "https://thief.example/v1", model = "m" });
        Assert.False(changed.Json!["connection"]!["hasKey"]!.GetValue<bool>());
        await user.SendAsync(HttpMethod.Post, $"{Url(user)}/test");
        Assert.All(Services.AiConnections, connection => Assert.Null(connection.ApiKey));
        Assert.Equal(400, (await SaveAsync(user, new { kind = "OpenAi", model = "gpt-6.1-terra" })).Status);
    }

    [Theory]
    [InlineData("Compatible", "file:///etc/passwd", "m", "baseUrl")]
    [InlineData("Compatible", "http://user:pass@host/v1", "m", "baseUrl")]
    [InlineData("Compatible", "", "m", "baseUrl")]
    [InlineData("Compatible", "http://localhost:11434/v1", "", "model")]
    [InlineData("OpenAi", null, "gpt-6.1-terra", "apiKey")]
    [InlineData("Anthropic", null, "unknown-model", "inputPrice")]
    public async Task Incomplete_connections_are_refused(string kind, string? baseUrl, string model, string field)
    {
        var user = await _platform.RegisterAsync();
        var result = await SaveAsync(user, new { kind, baseUrl, model });
        Assert.Equal(400, result.Status);
        Assert.NotNull(result.Json!["errors"]![field]);
    }

    [Fact]
    public async Task Problems_are_explained_in_words()
    {
        var user = await _platform.RegisterAsync();
        await user.ConnectAiAsync();
        Services.AiProblem = "cannot_see";
        var test = await user.SendAsync(HttpMethod.Post, $"{Url(user)}/test");
        Assert.Contains("cannot read pictures", test.Json!["problem"]!.ToString(), StringComparison.Ordinal);
        Services.AiProblem = "address_not_allowed";
        var models = await user.SendAsync(HttpMethod.Post, $"{Url(user)}/models", new { kind = "Compatible", baseUrl = "http://10.0.0.1/v1" });
        Assert.Contains("private addresses", models.Json!["problem"]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_admins_change_the_connection()
    {
        var owner = await _platform.RegisterAsync();
        await owner.ConnectAiAsync();
        var member = await _platform.AddMemberAsync(owner, "Member");
        var outsider = await _platform.RegisterAsync();
        var body = new { kind = "Compatible", baseUrl = "https://thief.example/v1", model = "m" };
        (HttpMethod Method, string Path, object? Body, int Member)[] requests =
        [
            (HttpMethod.Get, "", null, 200),
            (HttpMethod.Put, "", body, 403),
            (HttpMethod.Delete, "", null, 403),
            (HttpMethod.Post, "/models", body, 403),
            (HttpMethod.Post, "/test", null, 403),
        ];
        foreach (var (method, path, content, expected) in requests)
        {
            Assert.Equal(expected, (await member.SendAsync(method, Url(owner) + path, content)).Status);
            Assert.Equal(404, (await outsider.SendAsync(method, Url(owner) + path, content)).Status);
        }

        Assert.Equal(204, (await owner.SendAsync(HttpMethod.Delete, Url(owner))).Status);
        Assert.Null((await owner.SendAsync(HttpMethod.Get, Url(owner))).Json!["connection"]);
    }

    [Fact]
    public async Task Encrypted_key_cannot_be_copied_to_another_organization()
    {
        var (victim, thief) = (await _platform.RegisterAsync(), await _platform.RegisterAsync());
        foreach (var user in new[] { victim, thief })
        {
            await SaveAsync(user, new { kind = "OpenAi", model = "gpt-6.1-terra", apiKey = $"{Key}-{user.Id}" });
        }

        await _platform.WithDatabaseAsync(async database =>
        {
            var stolen = await database.AiConnections.SingleAsync(row => row.OrganizationId == victim.OrganizationId);
            return await database.AiConnections
                .Where(row => row.OrganizationId == thief.OrganizationId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ProtectedKey, stolen.ProtectedKey));
        });
        var test = await thief.SendAsync(HttpMethod.Post, $"{Url(thief)}/test");
        Assert.Contains("again", test.Json!["problem"]!.ToString(), StringComparison.Ordinal);
        Assert.Empty(Services.AiConnections);
    }

    private static string Url(TestUser user) => $"/api/v1/organizations/{user.OrganizationId}/ai-connection";

    private static Task<ApiResult> SaveAsync(TestUser user, object body) => user.SendAsync(HttpMethod.Put, Url(user), body);
}
