using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Generation;
using Vilco.Application.Jobs;
using Vilco.Domain.Jobs;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class GenerationFlowTests : IAsyncLifetime
{
    private readonly PlatformFixture _platform;

    public GenerationFlowTests(PlatformFixture platform)
    {
        _platform = platform;
        platform.Analysis.Reset();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private FakeAnalysisServices Services => _platform.Analysis;

    public async ValueTask InitializeAsync() => await _platform.DrainJobsAsync();

    public ValueTask DisposeAsync()
    {
        Services.Reset();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Approved_blueprint_becomes_a_download()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var job = await StartAsync(user, project, version);
        Assert.Equal("Generating", await StatusAsync(user, project));
        Assert.Equal("archive_missing", (await user.SendAsync(HttpMethod.Post, $"{job}/archive-link")).Code);
        await _platform.DrainJobsAsync();

        var detail = await GetAsync(user, job);
        Assert.Equal("Succeeded", Text(detail["generation"]!, "status"));
        Assert.Equal("ExportReady", await StatusAsync(user, project));
        var checks = detail["report"]!["checks"]!.AsArray().ToDictionary(check => Text(check!, "name"), check => Text(check!, "status"));
        Assert.Equal("passed", checks["build"]);
        Assert.Equal("not_run", checks["dependency_scan"]);
        Assert.Equal("not_run", checks["visual_comparison"]);

        var link = await user.SendAsync(HttpMethod.Post, $"{job}/archive-link");
        var response = await _platform.CreateAnonymous().Client.GetAsync(Text(link.Json!, "url"), Token);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        var content = await response.Content.ReadAsByteArrayAsync(Token);
        Assert.Equal(Text(detail["generation"]!, "archiveSha256"), ProjectArchive.Hash(content));
        using var archive = new ZipArchive(new MemoryStream(content));
        Assert.Equal(
            ["README.md", "src/main.tsx", "vilco/blueprint.json", "vilco/manifest.json", "vilco/quality-report.json"],
            archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));

        var capture = Assert.Single(detail["captures"]!.AsArray())!;
        var picture = await user.SendAsync(HttpMethod.Post, $"{job}/captures/{capture["id"]}/link");
        Assert.Equal(200, (await _platform.CreateAnonymous().SendAsync(HttpMethod.Get, Text(picture.Json!, "url"))).Status);

        // The same project can be generated again.
        await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        Assert.Equal("ExportReady", await StatusAsync(user, project));
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("missing")]
    [InlineData("not_run")]
    [InlineData("unknown-status")]
    [InlineData("crash")]
    [InlineData("artifact")]
    public async Task Anything_but_a_complete_pass_blocks_the_download(string problem)
    {
        var (user, project, version) = await CreateApprovedAsync();
        Services.ChangeBuild = result => problem switch
        {
            "missing" => result with { Checks = [.. result.Checks.Where(check => check.Name != "test")] },
            "artifact" => result with { Artifacts = [new GeneratedFile("backend/openapi.json", "{}")] },
            "crash" => new BuildResult([], [], [], "sandbox_timeout", "The build was stopped after 300 seconds."),
            _ => result with { Checks = [.. result.Checks.Select(check => check.Name == "test" ? check with { Status = problem, Log = "1 test failed" } : check)] },
        };
        var job = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();

        var detail = await GetAsync(user, job);
        Assert.Equal("Failed", Text(detail["generation"]!, "status"));
        Assert.Equal("Failed", await StatusAsync(user, project));
        Assert.Equal("archive_missing", (await user.SendAsync(HttpMethod.Post, $"{job}/archive-link")).Code);
    }

    [Fact]
    public async Task Unsafe_or_secret_files_never_reach_the_sandbox()
    {
        var (user, project, version) = await CreateApprovedAsync();
        Services.ChangeFiles = files => [.. files, new("../escape.txt", "x")];
        var unsafeJob = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        Assert.Equal("Failed", Text((await GetAsync(user, unsafeJob))["generation"]!, "status"));

        Services.ChangeFiles = files => [.. files, new("src/x.ts", "\"AKIAIOSFODNN7EXAMPLE\"")];
        var secretJob = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        var failure = Text((await GetAsync(user, secretJob))["generation"]!, "failureSummary");
        Assert.Contains("password or key", failure, StringComparison.Ordinal);
        Assert.DoesNotContain("AKIA", failure, StringComparison.Ordinal);
        Assert.Equal(0, Services.BuildCalls);
    }

    [Fact]
    public async Task Missing_build_environment_is_retried_and_then_explained()
    {
        var (user, project, version) = await CreateApprovedAsync();
        Services.ChangeBuild = _ => throw new TransientJobException("sandbox_unavailable", "The build environment is not available.");
        var job = await StartAsync(user, project, version);
        for (var round = 0; round < 3; round++)
        {
            await _platform.WithDatabaseAsync(database => database.Jobs
                .Where(item => item.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.AvailableAtUtc, item => item.CreatedAtUtc), Token));
            await _platform.DrainJobsAsync();
        }

        Assert.Equal(3, Services.BuildCalls);
        Assert.Contains("not available", Text((await GetAsync(user, job))["generation"]!, "failureSummary"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generation_can_be_cancelled()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var job = await StartAsync(user, project, version);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{job}/cancel")).Status);
        await _platform.DrainJobsAsync();
        Assert.Equal("Cancelled", Text((await GetAsync(user, job))["generation"]!, "status"));
        Assert.Equal("Cancelled", await StatusAsync(user, project));
        Assert.Equal(0, Services.BuildCalls);
        Assert.Equal("generation_finished", (await user.SendAsync(HttpMethod.Post, $"{job}/cancel")).Code);
    }

    [Fact]
    public async Task Only_an_approved_and_current_blueprint_can_be_generated()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var revision = await user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/blueprints/{version}/revise");
        var draft = Text(revision.Json!["version"]!, "id");
        Assert.Equal("blueprint_not_approved", (await TryStartAsync(user, project, draft)).Code);
        Assert.Equal("project_not_ready", (await TryStartAsync(user, project, version)).Code);
    }

    [Fact]
    public async Task Repeated_and_parallel_starts_create_one_generation()
    {
        var (user, project, version) = await CreateApprovedAsync();
        user.Client.DefaultRequestHeaders.Add("Idempotency-Key", "same");
        var first = await TryStartAsync(user, project, version);
        var second = await TryStartAsync(user, project, version);
        Assert.Equal(Text(first.Json!, "id"), Text(second.Json!, "id"));
        user.Client.DefaultRequestHeaders.Remove("Idempotency-Key");
        await _platform.DrainJobsAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => TryStartAsync(user, project, version)));
        Assert.Single(results, result => result.Status == 202);
        await _platform.DrainJobsAsync();
    }

    [Fact]
    public async Task Another_tenant_cannot_reach_a_generation()
    {
        var (owner, project, version) = await CreateApprovedAsync();
        var job = await StartAsync(owner, project, version);
        await _platform.DrainJobsAsync();
        var capture = (await GetAsync(owner, job))["captures"]![0]!["id"];
        var (outsider, otherProject, otherVersion) = await CreateApprovedAsync();
        var viewer = await _platform.AddMemberAsync(owner, "Viewer");

        (HttpMethod Method, string Url, int ViewerStatus)[] requests =
        [
            (HttpMethod.Get, job, 200),
            (HttpMethod.Get, $"{job}/quality-report", 200),
            (HttpMethod.Get, $"/api/v1/projects/{project}/generation-jobs", 200),
            (HttpMethod.Post, $"{job}/archive-link", 200),
            (HttpMethod.Post, $"{job}/captures/{capture}/link", 200),
            (HttpMethod.Post, $"{job}/cancel", 403),
        ];
        foreach (var (method, url, viewerStatus) in requests)
        {
            var statuses = ((await outsider.SendAsync(method, url)).Status, (await viewer.SendAsync(method, url)).Status);
            Assert.True(statuses == (404, viewerStatus), $"{method} {url} returned {statuses}");
        }

        Assert.Equal(404, (await TryStartAsync(outsider, project, version)).Status);
        Assert.Equal(403, (await TryStartAsync(viewer, project, version)).Status);
        Assert.Equal(404, (await TryStartAsync(outsider, otherProject, version)).Status);
        var ownJob = await StartAsync(outsider, otherProject, otherVersion);
        Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Post, $"{ownJob}/captures/{capture}/link")).Status);
        await _platform.DrainJobsAsync();
    }

    private static string Text(JsonNode node, string field) => node[field]?.ToString() ?? string.Empty;

    private static async Task<JsonNode> GetAsync(TestUser user, string url) =>
        (await user.SendAsync(HttpMethod.Get, url)).Json!;

    private static async Task<string> StatusAsync(TestUser user, Guid project) =>
        Text(await GetAsync(user, $"/api/v1/projects/{project}"), "status");

    private static Task<ApiResult> TryStartAsync(TestUser user, Guid project, string version) =>
        user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/generation-jobs", new { blueprintVersionId = version });

    private static async Task<string> StartAsync(TestUser user, Guid project, string version)
    {
        var result = await TryStartAsync(user, project, version);
        Assert.True(result.Status == 202, $"returned {result.Status}: {result.Json}");
        return $"/api/v1/generation-jobs/{result.Json!["id"]}";
    }

    private async Task<(TestUser User, Guid Project, string Version)> CreateApprovedAsync()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        var root = $"/api/v1/projects/{project}";
        await user.UploadAsync(project, Samples.Png(1000));
        await _platform.DrainJobsAsync();
        await user.SendAsync(HttpMethod.Post, $"{root}/analysis", new { mode = "Local" });
        await Task.Delay(10, Token);
        await _platform.DrainJobsAsync();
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
}
