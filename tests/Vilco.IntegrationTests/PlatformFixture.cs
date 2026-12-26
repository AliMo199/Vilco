using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vilco.Application.Ai;
using Vilco.Application.Analysis;
using Vilco.Application.Codebases;
using Vilco.Application.Generation;
using Vilco.Application.Usage;
using Vilco.Infrastructure.Background;
using Vilco.Infrastructure.Persistence;

namespace Vilco.IntegrationTests;

[CollectionDefinition(Name)]
public sealed class PlatformCollection : ICollectionFixture<PlatformFixture>
{
    public const string Name = "platform";
}

/// <summary>Hosts the real API on a disposable SQL Server database. Workers run only when a test asks.</summary>
public sealed class PlatformFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Password = "correct horse battery staple";

    private static readonly CancellationToken Token = CancellationToken.None;

    private readonly string _workDirectory = Directory.CreateTempSubdirectory("vilco-tests-").FullName;

    private readonly string _connection = string.Format(
        System.Globalization.CultureInfo.InvariantCulture,
        Environment.GetEnvironmentVariable("VILCO_TEST_SQL")
            ?? "Server=(localdb)\\MSSQLLocalDB;Database={0};Integrated Security=true;TrustServerCertificate=true",
        $"VilcoTests_{Guid.NewGuid():N}");

    public FakeAnalysisServices Analysis { get; } = new();

    /// <summary>Tests can lower a limit for a while.</summary>
    public QuotaLimits Quotas { get; set; } = new();

    public string MailDirectory => Path.Combine(_workDirectory, "mail");

    public string ObjectDirectory => Path.Combine(_workDirectory, "objects");

    public async ValueTask InitializeAsync() =>
        await WithDatabaseAsync(async database =>
        {
            await database.Database.MigrateAsync(Token);
            return 0;
        });

    public override async ValueTask DisposeAsync()
    {
        await WithDatabaseAsync(database => database.Database.EnsureDeletedAsync(Token));
        await base.DisposeAsync();
        Directory.Delete(_workDirectory, recursive: true);
    }

    public async Task<T> WithDatabaseAsync<T>(Func<VilcoDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<VilcoDbContext>());
    }

    public async Task DrainJobsAsync()
    {
        var runner = Services.GetRequiredService<JobRunner>();
        while (await runner.RunNextAsync(Token))
        {
        }
    }

    public TestUser CreateAnonymous() => new(CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
    }));

    public async Task<TestUser> RegisterAsync(string name = "Test User")
    {
        var user = CreateAnonymous();
        user.Email = $"{Guid.NewGuid():N}@example.test";
        var account = await user.SendAsync(HttpMethod.Post, "/api/v1/auth/register", new
        {
            user.Email,
            Password,
            DisplayName = name,
            OrganizationName = $"{name} org",
        });
        account.Response.EnsureSuccessStatusCode();
        user.Id = account.Json!["id"]!.GetValue<Guid>();
        var organizations = await user.SendAsync(HttpMethod.Get, "/api/v1/organizations");
        user.OrganizationId = organizations.Json![0]!["id"]!.GetValue<Guid>();
        return user;
    }

    /// <summary>Follows the newest emailed link of the given kind.</summary>
    public (Guid UserId, string Token) ReadLink(Guid userId, string page)
    {
        var file = Directory.GetFiles(MailDirectory, $"*-{page}-{userId:N}.txt").Order().Last();
        var fragment = File.ReadAllLines(file).Last(line => line.Length > 0).Split('#')[1];
        var values = HttpUtility.ParseQueryString(fragment);
        return (Guid.Parse(values["user"]!), values["token"]!);
    }

    public async Task ConfirmEmailAsync(TestUser user)
    {
        var (userId, token) = ReadLink(user.Id, "confirm-email");
        var result = await user.SendAsync(HttpMethod.Post, "/api/v1/auth/confirm-email", new { userId, token });
        result.Response.EnsureSuccessStatusCode();
    }

    /// <summary>Adds a new confirmed user to the owner's organization.</summary>
    public async Task<TestUser> AddMemberAsync(TestUser owner, string role)
    {
        var member = await RegisterAsync(role);
        await ConfirmEmailAsync(member);
        var result = await owner.SendAsync(
            HttpMethod.Post,
            $"/api/v1/organizations/{owner.OrganizationId}/members",
            new { member.Email, role });
        result.Response.EnsureSuccessStatusCode();
        return member;
    }

    /// <summary>A project with one screen and an approved Blueprint, ready to generate.</summary>
    public async Task<(TestUser User, Guid Project, string Version)> CreateApprovedProjectAsync(TestUser? owner = null)
    {
        var user = owner ?? await RegisterAsync();
        var project = await user.CreateProjectAsync();
        var root = $"/api/v1/projects/{project}";
        await user.UploadAsync(project, Samples.Png(1000));
        await DrainJobsAsync();
        await user.SendAsync(HttpMethod.Post, $"{root}/analysis", new { mode = "Local" });
        await Task.Delay(10, Token);
        await DrainJobsAsync();
        foreach (var question in (await user.SendAsync(HttpMethod.Post, $"{root}/questions/refresh")).Json!.AsArray())
        {
            await user.SendAsync(
                HttpMethod.Put,
                $"{root}/questions/{question!["id"]}/answer",
                new { rowVersion = Text(question, "rowVersion") });
        }

        var draft = (await user.SendAsync(HttpMethod.Post, $"{root}/blueprints")).Json!["version"]!;
        var approval = await user.SendAsync(
            HttpMethod.Post,
            $"{root}/blueprints/{draft["id"]}/approve",
            new { contentHash = Text(draft, "contentHash") });
        Assert.True(approval.Status == 200, $"returned {approval.Status}: {approval.Json}");
        return (user, project, Text(draft, "id"));
    }

    private static string Text(JsonNode node, string field) => node[field]?.ToString() ?? string.Empty;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Vilco", _connection);
        builder.UseSetting("App:PublicUrl", "http://localhost");
        builder.UseSetting("Storage:Provider", "Local");
        builder.UseSetting("Storage:LocalDirectory", ObjectDirectory);
        builder.UseSetting("Messaging:Provider", "Log");
        builder.UseSetting("Email:Provider", "Pickup");
        builder.UseSetting("Email:PickupDirectory", MailDirectory);
        builder.UseSetting("Services:Key", "tests");
        builder.UseSetting("Services:DesignProcessorUrl", "http://unused.invalid");
        builder.UseSetting("Services:AiOrchestratorUrl", "http://unused.invalid");
        builder.UseSetting("Services:GenerationUrl", "http://unused.invalid");
        builder.UseSetting("Services:ExecutionUrl", "http://unused.invalid");
        builder.UseSetting("Workers:Enabled", "false");
        builder.UseSetting("Logging:LogLevel:Default", "None");
        builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "None");
        builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "None");
        builder.UseSetting("RateLimits:AuthPerMinute", "100000");
        builder.UseSetting("RateLimits:StartsPerMinute", "100000");
        builder.UseSetting("RateLimits:RequestsPerMinute", "100000");
        builder.UseSetting("Uploads:MaxFileBytes", "1048576");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IDesignProcessor>(Analysis);
            services.AddSingleton<IAiOrchestrator>(Analysis);
            services.AddSingleton<IAiConnectionTester>(Analysis);
            services.AddSingleton<IGenerationEngine>(Analysis);
            services.AddSingleton<IExecutionService>(Analysis);
            services.AddSingleton<IDependencyScanner>(Analysis);
            services.AddSingleton<ICodeEditor>(Analysis);
            services.AddSingleton<ICodeChecker>(Analysis);
            services.AddTransient(_ => Quotas);
        });
    }
}

public sealed record ApiResult(HttpResponseMessage Response, JsonNode? Json)
{
    public int Status => (int)Response.StatusCode;

    public string? Code => Json?["code"]?.GetValue<string>();
}

public sealed class TestUser(HttpClient client)
{
    public HttpClient Client { get; } = client;

    public Guid Id { get; set; }

    public string Email { get; set; } = string.Empty;

    public Guid OrganizationId { get; set; }

    public async Task<ApiResult> SendAsync(HttpMethod method, string url, object? body = null, bool withClientHeader = true)
    {
        using var request = new HttpRequestMessage(method, url);
        if (withClientHeader)
        {
            request.Headers.Add("X-Vilco-Client", "tests");
        }

        request.Content = body as HttpContent ?? (body is null ? null : JsonContent.Create(body));
        var response = await Client.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var isJson = response.Content.Headers.ContentType?.MediaType?.EndsWith("json", StringComparison.Ordinal) == true;
        return new ApiResult(response, isJson && text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    /// <summary>Connects a model on "this computer" that needs no key.</summary>
    public async Task ConnectAiAsync(string baseUrl = "http://localhost:11434/v1")
    {
        var result = await SendAsync(
            HttpMethod.Put,
            $"/api/v1/organizations/{OrganizationId}/ai-connection",
            new { kind = "Compatible", baseUrl, model = "local-model" });
        Assert.True(result.Status == 200, $"returned {result.Status}: {result.Json}");
    }

    public async Task<Guid> CreateProjectAsync(string name = "Storefront", string kind = "Design")
    {
        var result = await SendAsync(HttpMethod.Post, "/api/v1/projects", new { OrganizationId, name, kind });
        Assert.Equal(201, result.Status);
        return result.Json!["id"]!.GetValue<Guid>();
    }

    public Task<ApiResult> UploadAsync(
        Guid projectId,
        byte[] content,
        string fileName = "screen.png",
        string contentType = "image/png")
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return SendAsync(
            HttpMethod.Post,
            $"/api/v1/projects/{projectId}/design-assets",
            new MultipartFormDataContent { { file, "file", fileName } });
    }
}

public static class Samples
{
    /// <summary>A real, decodable PNG: a blue rectangle on white.</summary>
    public static byte[] DrawnPng(int width, int height)
    {
        var rows = new MemoryStream();
        using (var compressor = new ZLibStream(rows, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                compressor.WriteByte(0);
                for (var x = 0; x < width; x++)
                {
                    var isInside = x >= width / 4 && x < width * 3 / 4 && y >= height / 3 && y < height / 2;
                    compressor.Write(isInside ? [0x1F, 0x4F, 0xD8] : [0xFF, 0xFF, 0xFF]);
                }
            }
        }

        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        (header[8], header[9]) = (8, 2);
        return
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
            .. Chunk("IHDR"u8, header),
            .. Chunk("IDAT"u8, rows.ToArray()),
            .. Chunk("IEND"u8, []),
        ];
    }

    /// <summary>A PNG header plus random bytes, so each sample has a different hash.</summary>
    public static byte[] Png(int width = 1440, int height = 900, int padding = 64)
    {
        byte[] header =
        [
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8,
            (byte)(width >> 24), (byte)(width >> 16), (byte)(width >> 8), (byte)width,
            (byte)(height >> 24), (byte)(height >> 16), (byte)(height >> 8), (byte)height,
            8, 6, 0, 0, 0, 0, 0, 0, 0,
        ];
        var tail = new byte[padding];
        Random.Shared.NextBytes(tail);
        return [.. header, .. tail];
    }

    private static byte[] Chunk(ReadOnlySpan<byte> type, byte[] data)
    {
        byte[] body = [.. type, .. data];
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        var checksum = uint.MaxValue;
        foreach (var value in body)
        {
            checksum ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                checksum = (checksum & 1) == 1 ? (checksum >> 1) ^ 0xEDB88320 : checksum >> 1;
            }
        }

        var trailer = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, ~checksum);
        return [.. length, .. body, .. trailer];
    }
}
