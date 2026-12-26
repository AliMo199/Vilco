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
        Assert.Equal("passed", checks["dependency_scan"]);
        Assert.Equal("warning", checks["visual_comparison"]);
        var screen = Assert.Single(detail["report"]!["screens"]!.AsArray())!;
        Assert.Equal(0.6, screen["similarity"]!.GetValue<double>());
        Assert.Equal("position", Text(screen["differences"]![0]!, "kind"));

        var link = await user.SendAsync(HttpMethod.Post, $"{job}/archive-link");
        var response = await _platform.CreateAnonymous().Client.GetAsync(Text(link.Json!, "url"), Token);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        var content = await response.Content.ReadAsByteArrayAsync(Token);
        Assert.Equal(Text(detail["generation"]!, "archiveSha256"), ProjectArchive.Hash(content));
        using var archive = new ZipArchive(new MemoryStream(content));
        Assert.Equal(
            ["README.md", "package-lock.json", "src/main.tsx", "vilco/blueprint.json", "vilco/manifest.json", "vilco/quality-report.json"],
            archive.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));

        var capture = Assert.Single(detail["captures"]!.AsArray())!;
        var picture = await user.SendAsync(HttpMethod.Post, $"{job}/captures/{capture["id"]}/link");
        Assert.Equal(200, (await _platform.CreateAnonymous().SendAsync(HttpMethod.Get, Text(picture.Json!, "url"))).Status);

        var difference = await user.SendAsync(HttpMethod.Post, $"{job}/captures/{capture["id"]}/difference-link");
        Assert.Equal(200, (await _platform.CreateAnonymous().SendAsync(HttpMethod.Get, Text(difference.Json!, "url"))).Status);

        // The same project can be generated again.
        await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        Assert.Equal("ExportReady", await StatusAsync(user, project));
    }

    [Fact]
    public async Task Repair_creates_a_better_version_and_keeps_the_original()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var original = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        Assert.True((await GetAsync(user, original))["repair"]!["isAvailable"]!.GetValue<bool>());

        var repair = await RepairAsync(user, original);
        Assert.Equal("Repairing", await StatusAsync(user, project));
        Assert.Equal("repair_unavailable", (await user.SendAsync(HttpMethod.Post, $"{original}/repair")).Code);
        await _platform.DrainJobsAsync();

        var improved = await GetAsync(user, repair);
        Assert.Equal(("Succeeded", "Improved"), (Text(improved["generation"]!, "status"), Text(improved["generation"]!, "repairOutcome")));
        Assert.Equal("improved", Text(improved["report"]!["repair"]!, "outcome"));
        Assert.Equal(0.9, improved["generation"]!["visualScore"]!.GetValue<double>());
        Assert.False(improved["repair"]!["isAvailable"]!.GetValue<bool>());
        var before = await GetAsync(user, original);
        Assert.Equal(Text(improved["generation"]!, "id"), Text(before, "betterVersionId"));
        Assert.Equal("repair_unavailable", (await user.SendAsync(HttpMethod.Post, $"{original}/repair")).Code);
        Assert.Equal("ExportReady", await StatusAsync(user, project));
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Post, $"{original}/archive-link")).Status);
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Post, $"{repair}/archive-link")).Status);
    }

    [Fact]
    public async Task Repair_that_does_not_help_points_back_to_the_original()
    {
        var (user, project, version) = await CreateApprovedAsync();
        Services.Compare = shifts => FakeAnalysisServices.Comparison(shifts.Count == 0 ? 0.6 : 0.5) with
        {
            Measurements = [new("any", 0, -40, 1)],
        };
        var original = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        var repair = await RepairAsync(user, original);
        await _platform.DrainJobsAsync();

        var detail = await GetAsync(user, repair);
        Assert.Equal("NotImproved", Text(detail["generation"]!, "repairOutcome"));
        Assert.EndsWith(Text(detail, "betterVersionId"), original, StringComparison.Ordinal);
        Assert.Equal("repair_unavailable", (await user.SendAsync(HttpMethod.Post, $"{repair}/repair")).Code);
    }

    [Fact]
    public async Task Repairs_stop_after_two_attempts_and_a_failure_keeps_the_original()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var original = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();

        // A cancelled attempt does not count.
        var cancelled = await RepairAsync(user, original);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{cancelled}/cancel")).Status);
        await _platform.DrainJobsAsync();
        Assert.Equal("ExportReady", await StatusAsync(user, project));

        Services.ChangeBuild = _ => new BuildResult([], [], [], "sandbox_timeout", "The build was stopped.");
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var repair = await RepairAsync(user, original);
            await _platform.DrainJobsAsync();
            var failed = (await GetAsync(user, repair))["generation"]!;
            Assert.Equal(("Failed", attempt), (Text(failed, "status"), failed["repairAttempt"]!.GetValue<int>()));
            Assert.Equal("ExportReady", await StatusAsync(user, project));
        }

        Assert.Equal("repair_unavailable", (await user.SendAsync(HttpMethod.Post, $"{original}/repair")).Code);
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Post, $"{original}/archive-link")).Status);
    }

    [Fact]
    public async Task Parallel_repair_requests_start_one_repair()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var original = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        var results = await Task.WhenAll(
            Enumerable.Range(0, 4).Select(_ => user.SendAsync(HttpMethod.Post, $"{original}/repair")));
        Assert.Single(results, result => result.Status == 202);
        Assert.All(results.Where(result => result.Status != 202), result => Assert.Equal(409, result.Status));
        await _platform.DrainJobsAsync();
    }

    [Fact]
    public async Task Inspection_problems_are_reported_and_never_block_the_download()
    {
        var (user, project, version) = await CreateApprovedAsync();
        Services.Compare = _ => throw new HttpRequestException("processor stopped");
        Services.Scan = () => throw new HttpRequestException("no network");
        var job = await StartAsync(user, project, version);
        for (var round = 0; round < 3; round++)
        {
            await _platform.WithDatabaseAsync(database => database.Jobs
                .Where(item => item.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.AvailableAtUtc, item => item.CreatedAtUtc), Token));
            await _platform.DrainJobsAsync();
        }

        var detail = await GetAsync(user, job);
        Assert.Equal("Succeeded", Text(detail["generation"]!, "status"));
        Assert.Equal(("not_run", "not_run"), (Check(detail, "visual_comparison"), Check(detail, "dependency_scan")));
        Assert.False(detail["repair"]!["isAvailable"]!.GetValue<bool>());
        Assert.Equal(1, Services.BuildCalls);

        Services.Compare = null;
        Services.Scan = () => [new(new("npm", "left-pad", "1.0.0", true), "GHSA-1", "high", "Bad <b>padding</b>")];
        var second = await GetAsync(user, await FinishAsync(user, project, version));
        Assert.Equal("warning", Check(second, "dependency_scan"));
        Services.Scan = () => null;
        Assert.Equal("not_run", Check(await GetAsync(user, await FinishAsync(user, project, version)), "dependency_scan"));
    }

    [Fact]
    public async Task Deleting_a_design_removes_the_pictures_that_show_it()
    {
        var (user, project, version) = await CreateApprovedAsync();
        var job = await FinishAsync(user, project, version);
        var capture = (await GetAsync(user, job))["captures"]![0]!;
        var link = await user.SendAsync(HttpMethod.Post, $"{job}/captures/{capture["id"]}/difference-link");
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Delete, $"/api/v1/projects/{project}/design-assets/{capture["assetId"]}")).Status);
        await _platform.DrainJobsAsync();

        Assert.Equal(404, (await user.SendAsync(HttpMethod.Post, $"{job}/captures/{capture["id"]}/difference-link")).Status);
        Assert.Equal(404, (await _platform.CreateAnonymous().SendAsync(HttpMethod.Get, Text(link.Json!, "url"))).Status);
        Assert.DoesNotContain(
            Directory.GetFiles(_platform.ObjectDirectory, "*-difference.png", SearchOption.AllDirectories),
            path => path.Contains(project.ToString("N"), StringComparison.Ordinal));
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
            (HttpMethod.Post, $"{job}/captures/{capture}/difference-link", 200),
            (HttpMethod.Post, $"{job}/repair", 403),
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
        Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Post, $"{ownJob}/captures/{capture}/difference-link")).Status);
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

    private static string Check(JsonNode detail, string name) =>
        Text(detail["report"]!["checks"]!.AsArray().Single(check => Text(check!, "name") == name)!, "status");

    private static async Task<string> RepairAsync(TestUser user, string generation)
    {
        var result = await user.SendAsync(HttpMethod.Post, $"{generation}/repair");
        Assert.True(result.Status == 202, $"returned {result.Status}: {result.Json}");
        return $"/api/v1/generation-jobs/{result.Json!["id"]}";
    }

    private async Task<string> FinishAsync(TestUser user, Guid project, string version)
    {
        var job = await StartAsync(user, project, version);
        await _platform.DrainJobsAsync();
        return job;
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
