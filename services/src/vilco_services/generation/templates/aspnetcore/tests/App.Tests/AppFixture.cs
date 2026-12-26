using System.Net.Http.Json;
using System.Text.Json.Nodes;
using App.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace App.Tests;

[CollectionDefinition(Name)]
public sealed class AppCollection : ICollectionFixture<AppFixture>
{
    public const string Name = "app";
}

/// <summary>Runs the real API on a new, empty SQL Server database, which is deleted afterwards.</summary>
public sealed class AppFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _connection = (Environment.GetEnvironmentVariable("TEST_SQL")
        ?? "Server=(localdb)\\MSSQLLocalDB;Database={0};Integrated Security=true;TrustServerCertificate=true")
        .Replace("{0}", $"AppTests_{Guid.NewGuid():N}", StringComparison.Ordinal);

    public async ValueTask InitializeAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await using (var scope = Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
    }

    public async Task<Guid> SaveAsync<TRecord>(TRecord record, Func<TRecord, Guid> readId)
        where TRecord : class
    {
        await using var scope = Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        database.Add(record);
        await database.SaveChangesAsync();
        return readId(record);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:App", _connection);
        builder.UseSetting("RateLimits:AccountPerMinute", "100000");
        builder.UseSetting("Logging:LogLevel:Default", "None");
    }
}

public static class Requests
{
    public static async Task<(int Status, JsonNode? Body)> SendAsync(
        this HttpClient client,
        HttpMethod method,
        string url,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-App-Client", "tests");
        request.Content = body is null ? null : JsonContent.Create(body);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return ((int)response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }
}
