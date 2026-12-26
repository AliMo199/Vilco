using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Application.Jobs;
using Vilco.Domain.Jobs;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class AnalysisTests : IAsyncLifetime
{
    private static readonly ExternalProvider Provider = new("fake-ai", "fake-model");

    private readonly PlatformFixture _platform;

    public AnalysisTests(PlatformFixture platform)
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
    public async Task Local_analysis_can_be_reviewed_and_corrected()
    {
        var (user, project) = await CreateProjectAsync(1000, 1001);
        var run = await StartAsync(user, project);
        Assert.Equal("Processing", await StatusAsync(user, project));
        await FinishAsync();

        var result = await ReadAsync(user, run);
        Assert.Equal("Completed", Text(result["run"]!, "status"));
        Assert.True(result["isEditable"]!.GetValue<bool>());
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
        Assert.Equal(0, Services.AiCalls);
        var link = Assert.Single(result["links"]!.AsArray())!;
        Assert.Equal("Pending", Text(link, "reviewStatus"));

        var screen = $"{run}/screens/{result["screens"]![0]!["id"]}";
        var elements = (await ReadAsync(user, screen))["elements"]!.AsArray();
        var card = elements[0]!;
        var button = elements[1]!;
        var buttonUrl = $"{screen}/elements/{button["id"]}";
        Assert.Equal(Text(card, "id"), Text(button, "parentId"));
        Assert.Equal("Inferred", Text(button, "evidenceStatus"));

        var edit = Edit(button, ("name", "Buy now"));
        var edited = await user.SendAsync(HttpMethod.Put, buttonUrl, edit);
        Assert.Equal("ManuallyEdited", Text(edited.Json!, "evidenceStatus"));
        Assert.Equal("stale_version", (await user.SendAsync(HttpMethod.Put, buttonUrl, edit)).Code);

        await user.SendAsync(HttpMethod.Put, buttonUrl, Edit(edited.Json!, ("reviewStatus", "Rejected")));
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{screen}/accept-remaining")).Status);
        elements = (await ReadAsync(user, screen))["elements"]!.AsArray();
        Assert.Equal("UserConfirmed", Text(elements[0]!, "evidenceStatus"));
        Assert.Equal("Rejected", Text(elements[1]!, "reviewStatus"));

        var added = await user.SendAsync(HttpMethod.Post, $"{screen}/elements", new
        {
            type = "input",
            name = "Search",
            bounds = new { x = 0.1, y = 0.1, width = 0.2, height = 0.05 },
            reviewStatus = "Accepted",
        });
        Assert.Equal((201, "ManuallyEdited"), (added.Status, Text(added.Json!, "evidenceStatus")));

        var linkReview = new { reviewStatus = "Accepted", rowVersion = Text(link, "rowVersion") };
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Put, $"{run}/links/{link["id"]}", linkReview)).Status);
        var token = result["tokens"]![0]!;
        var badColor = new { value = "url(evil)", reviewStatus = "Accepted", rowVersion = Text(token, "rowVersion") };
        Assert.Equal(400, (await user.SendAsync(HttpMethod.Put, $"{run}/tokens/{token["id"]}", badColor)).Status);
    }

    [Theory]
    [InlineData("type", "\"spaceship\"")]
    [InlineData("name", "\"  \"")]
    [InlineData("bounds", "{\"x\":0.9,\"y\":0,\"width\":0.5,\"height\":0.1}")]
    [InlineData("bounds", "null")]
    public async Task Invalid_corrections_are_rejected(string field, string json)
    {
        var (user, project) = await CreateProjectAsync(1000);
        var run = await StartAsync(user, project);
        await FinishAsync();
        var screenId = (await ReadAsync(user, run))["screens"]![0]!["id"];
        var element = (await ReadAsync(user, $"{run}/screens/{screenId}"))["elements"]![0]!;
        var body = Edit(element);
        body[field] = JsonNode.Parse(json);
        var result = await user.SendAsync(HttpMethod.Put, $"{run}/screens/{screenId}/elements/{element["id"]}", body);
        Assert.Equal(400, result.Status);
    }

    [Fact]
    public async Task External_analysis_needs_consent_for_that_provider()
    {
        Services.Provider = Provider;
        var (user, project) = await CreateProjectAsync(1000);
        var member = await _platform.AddMemberAsync(user, "Member");
        var consent = $"/api/v1/organizations/{user.OrganizationId}/ai-consent";

        Assert.Equal("ai_consent_required", (await TryStartAsync(user, project, "External")).Code);
        Assert.Equal(403, (await member.SendAsync(HttpMethod.Put, consent, new { provider = "fake-ai" })).Status);
        Assert.Equal(400, (await user.SendAsync(HttpMethod.Put, consent, new { provider = "someone-else" })).Status);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Put, consent, new { provider = "fake-ai" })).Status);
        var options = await ReadAsync(member, $"/api/v1/projects/{project}/analysis-options");
        Assert.True(options["externalAllowed"]!.GetValue<bool>());

        // The operator switches providers, so the old permission no longer applies.
        Services.Provider = new ExternalProvider("another-ai", "m");
        Assert.Equal("ai_consent_required", (await TryStartAsync(user, project, "External")).Code);
        Services.Provider = Provider;

        // Permission is withdrawn after the job was queued.
        var run = await StartAsync(user, project, "External");
        await user.SendAsync(HttpMethod.Put, consent, new { provider = (string?)null });
        await FinishAsync();
        Assert.Equal(0, Services.AiCalls);
        var result = await ReadAsync(user, run);
        Assert.Equal("Failed", Text(result["run"]!, "status"));
        Assert.Contains("withdrawn", Text(result["screens"]![0]!, "failureSummary"), StringComparison.Ordinal);
        Assert.Equal("Failed", await StatusAsync(user, project));
    }

    [Fact]
    public async Task External_analysis_records_cost_and_uses_the_answer()
    {
        var (user, project) = await CreateConsentedProjectAsync(1000);
        var run = await StartAsync(user, project, "External");
        await FinishAsync();

        var result = await ReadAsync(user, run);
        Assert.Equal("Named by AI", Text(result["screens"]![0]!, "name"));
        Assert.Equal(0.01m, result["estimatedCostUsd"]!.GetValue<decimal>());
        Assert.Equal(1, Services.AiCalls);
    }

    [Fact]
    public async Task One_failed_screen_does_not_lose_the_others()
    {
        var (user, project) = await CreateConsentedProjectAsync(1000, 1001);
        Services.AiAnswer = width => width == 1000 ? Refused(0.02m) : Succeeded(width, 0.01m);
        var run = await StartAsync(user, project, "External");
        await FinishAsync();

        var result = await ReadAsync(user, run);
        Assert.Equal("Completed", Text(result["run"]!, "status"));
        Assert.Equal(["Failed", "Ready"], result["screens"]!.AsArray().Select(screen => Text(screen!, "status")));
        Assert.Equal(0.03m, result["estimatedCostUsd"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Cost_limit_stops_further_model_calls()
    {
        var (user, project) = await CreateConsentedProjectAsync(1000, 1001, 1002);
        Services.AiAnswer = width => Succeeded(width, 1.5m);
        var run = await StartAsync(user, project, "External");
        await FinishAsync();

        // The default limit is $2, so the second call crosses it and the third is not made.
        Assert.Equal(2, Services.AiCalls);
        var screens = (await ReadAsync(user, run))["screens"]!.AsArray();
        Assert.Single(screens, screen => Text(screen!, "failureSummary").Contains("cost limit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Monthly_limit_for_ai_covers_every_project_of_the_organization()
    {
        _platform.Quotas = new() { MaxAiCostPerMonthUsd = 1 };
        try
        {
            var (user, project) = await CreateConsentedProjectAsync(1000);
            Services.AiAnswer = width => Succeeded(width, 1.5m);
            await StartAsync(user, project, "External");
            await FinishAsync();

            var usage = (await user.SendAsync(HttpMethod.Get, $"/api/v1/organizations/{user.OrganizationId}/usage")).Json!;
            var cost = usage["items"]!.AsArray().Single(item => Text(item!, "key") == "ai_cost_usd")!;
            Assert.Equal((1.5m, 1m), (cost["used"]!.GetValue<decimal>(), cost["limit"]!.GetValue<decimal>()));

            var second = await user.CreateProjectAsync();
            await user.UploadAsync(second, Samples.Png(1001));
            await _platform.DrainJobsAsync();
            Assert.Equal("quota_exceeded", (await TryStartAsync(user, second, "External")).Code);
            Assert.Equal(1, Services.AiCalls);
            Assert.Equal(202, (await TryStartAsync(user, second, "Local")).Status);
            await FinishAsync();
        }
        finally
        {
            _platform.Quotas = new();
        }
    }

    [Fact]
    public async Task Temporary_failures_are_retried_and_finished_stages_are_reused()
    {
        var (user, project) = await CreateConsentedProjectAsync(1000);
        Services.AiAnswer = _ => new AiScreenResult(
            null,
            "ai_unavailable",
            true,
            [FakeAnalysisServices.Execution("unavailable", 0)]);
        var run = await StartAsync(user, project, "External");
        await _platform.DrainJobsAsync();
        Services.AiAnswer = null;
        await FinishAsync();

        Assert.Equal(2, Services.AiCalls);
        Assert.Equal(1, Services.ObserveCalls);
        Assert.Equal("Completed", Text((await ReadAsync(user, run))["run"]!, "status"));

        // The final step waited for the screen without using up attempts.
        var finalize = await _platform.WithDatabaseAsync(database => database.Jobs.AsNoTracking()
            .SingleAsync(job => job.ProjectId == project && job.Type == JobTypes.FinalizeAnalysis, Token));
        Assert.Equal((JobStatus.Succeeded, 1), (finalize.Status, finalize.AttemptCount));
    }

    [Fact]
    public async Task Invalid_service_output_is_never_saved()
    {
        var (user, project) = await CreateProjectAsync(1000);
        Services.ChangeObservation = observation => observation with
        {
            LocalAnalysis = observation.LocalAnalysis with
            {
                Elements = [.. observation.LocalAnalysis.Elements.Select(element => element with { ParentKey = "go" })],
            },
        };
        var run = await StartAsync(user, project);
        await FinishAsync();

        var screen = (await ReadAsync(user, run))["screens"]![0]!;
        Assert.Equal(("Failed", 0), (Text(screen, "status"), screen["elementCount"]!.GetValue<int>()));
    }

    [Fact]
    public async Task Failed_comparison_fails_the_run_and_a_new_one_can_start()
    {
        var (user, project) = await CreateProjectAsync(1000);
        Services.FailComparison = true;
        var run = await StartAsync(user, project);
        await FinishAsync();
        Assert.Equal("Failed", Text((await ReadAsync(user, run))["run"]!, "status"));
        Assert.Equal("Failed", await StatusAsync(user, project));

        Services.FailComparison = false;
        await StartAsync(user, project);
        await FinishAsync();
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
    }

    [Fact]
    public async Task Cancelling_stops_every_screen()
    {
        var (user, project) = await CreateProjectAsync(1000, 1001);
        var run = await StartAsync(user, project);

        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{run}/cancel")).Status);
        await FinishAsync();

        var result = await ReadAsync(user, run);
        Assert.Equal("Cancelled", Text(result["run"]!, "status"));
        Assert.All(result["screens"]!.AsArray(), screen => Assert.Equal("Cancelled", Text(screen!, "status")));
        Assert.Equal(0, Services.ObserveCalls);
        Assert.Equal("Cancelled", await StatusAsync(user, project));
        Assert.Equal("analysis_finished", (await user.SendAsync(HttpMethod.Post, $"{run}/cancel")).Code);
    }

    [Fact]
    public async Task Repeated_and_parallel_starts_create_one_run()
    {
        var (user, project) = await CreateProjectAsync(1000);
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => TryStartAsync(user, project, "Local")));
        Assert.Single(results, result => result.Status == 202);
        Assert.All(results, result => Assert.True(result.Status is 202 or 409, $"returned {result.Status}"));
        await FinishAsync();

        user.Client.DefaultRequestHeaders.Add("Idempotency-Key", "same-key");
        var first = await TryStartAsync(user, project, "Local");
        var second = await TryStartAsync(user, project, "Local");
        Assert.Equal(Text(first.Json!, "id"), Text(second.Json!, "id"));
        await FinishAsync();
    }

    [Fact]
    public async Task Analysis_needs_checked_files_and_blocks_changes_while_running()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        Assert.Equal("no_assets", (await TryStartAsync(user, project, "Local")).Code);
        var asset = await user.UploadAsync(project, Samples.Png());
        Assert.Equal("assets_pending", (await TryStartAsync(user, project, "Local")).Code);
        await _platform.DrainJobsAsync();

        await StartAsync(user, project);
        Assert.Equal("project_busy", (await user.UploadAsync(project, Samples.Png())).Code);
        var assetUrl = $"/api/v1/projects/{project}/design-assets/{asset.Json!["id"]}";
        Assert.Equal("project_busy", (await user.SendAsync(HttpMethod.Delete, assetUrl)).Code);
        await FinishAsync();
    }

    [Fact]
    public async Task Only_the_latest_analysis_can_be_changed()
    {
        var (user, project) = await CreateProjectAsync(1000);
        var first = await StartAsync(user, project);
        await FinishAsync();
        await StartAsync(user, project);
        await FinishAsync();

        var old = await ReadAsync(user, first);
        Assert.False(old["isEditable"]!.GetValue<bool>());
        var url = $"{first}/screens/{old["screens"]![0]!["id"]}/accept-remaining";
        Assert.Equal("analysis_read_only", (await user.SendAsync(HttpMethod.Post, url)).Code);
    }

    [Fact]
    public async Task Deleting_a_file_removes_everything_derived_from_it()
    {
        var (user, project) = await CreateProjectAsync(1000, 1001);
        var run = await StartAsync(user, project);
        await FinishAsync();
        var before = await ReadAsync(user, run);
        var screen = before["screens"]![0]!;
        Assert.Single(before["sharedPatterns"]!.AsArray());

        await user.SendAsync(HttpMethod.Delete, $"/api/v1/projects/{project}/design-assets/{screen["assetId"]}");
        await _platform.DrainJobsAsync();

        var after = await ReadAsync(user, run);
        Assert.Single(after["screens"]!.AsArray());
        Assert.Empty(after["links"]!.AsArray());
        Assert.Empty(after["sharedPatterns"]!.AsArray());
        var screenId = screen["id"]!.GetValue<Guid>();
        var files = Directory
            .GetDirectories(_platform.ObjectDirectory, project.ToString("N"), SearchOption.AllDirectories)
            .SelectMany(directory => Directory.GetFiles(directory, "*", SearchOption.AllDirectories));
        Assert.DoesNotContain(files, file =>
            file.Contains(screenId.ToString("N"), StringComparison.Ordinal)
            || file.EndsWith("cross-screen.json", StringComparison.Ordinal));
        Assert.False(await _platform.WithDatabaseAsync(database =>
            database.DesignElements.AnyAsync(element => element.ScreenId == screenId, Token)));
    }

    [Fact]
    public async Task Undecodable_upload_is_never_shown()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        Services.RejectImages = true;
        var asset = (await user.UploadAsync(project, Samples.Png())).Json!["id"];
        await _platform.DrainJobsAsync();
        var linkUrl = $"/api/v1/projects/{project}/design-assets/{asset}/content-link";
        Assert.Equal("asset_not_ready", (await user.SendAsync(HttpMethod.Post, linkUrl)).Code);
        var jobs = await ReadAsync(user, $"/api/v1/projects/{project}/jobs");
        Assert.Equal("undecodable_image", Text(jobs["items"]![0]!, "failureCode"));
    }

    [Fact]
    public async Task Another_tenant_cannot_read_or_change_an_analysis()
    {
        var (owner, project) = await CreateProjectAsync(1000, 1001);
        var run = await StartAsync(owner, project);
        await FinishAsync();
        var result = await ReadAsync(owner, run);
        var screenId = result["screens"]![0]!["id"];
        var screen = $"{run}/screens/{screenId}";
        var element = (await ReadAsync(owner, screen))["elements"]![0]!;
        var (outsider, otherProject) = await CreateProjectAsync(1000);
        var otherRun = await StartAsync(outsider, otherProject);
        await FinishAsync();
        var viewer = await _platform.AddMemberAsync(owner, "Viewer");
        var review = new { name = "X", value = "#000000", reviewStatus = "Accepted", rowVersion = "" };

        (HttpMethod Method, string Url, object? Body)[] changes =
        [
            (HttpMethod.Post, $"/api/v1/projects/{project}/analysis", new { mode = "Local" }),
            (HttpMethod.Post, $"{run}/cancel", null),
            (HttpMethod.Put, screen, review),
            (HttpMethod.Post, $"{screen}/accept-remaining", null),
            (HttpMethod.Post, $"{screen}/elements", Edit(element)),
            (HttpMethod.Put, $"{screen}/elements/{element["id"]}", Edit(element)),
            (HttpMethod.Put, $"{run}/tokens/{result["tokens"]![0]!["id"]}", review),
            (HttpMethod.Put, $"{run}/links/{result["links"]![0]!["id"]}", review),
        ];
        foreach (var (method, url, body) in changes)
        {
            var statuses = (
                (await outsider.SendAsync(method, url, body)).Status,
                (await viewer.SendAsync(method, url, body)).Status);
            Assert.True(statuses == (404, 403), $"{method} {url} returned {statuses}");
        }

        string[] reads =
        [
            run,
            screen,
            $"/api/v1/projects/{project}/analysis",
            $"/api/v1/projects/{project}/analysis-options",
        ];
        foreach (var url in reads)
        {
            Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Get, url)).Status);
            Assert.Equal(200, (await viewer.SendAsync(HttpMethod.Get, url)).Status);
        }

        // The owner's IDs placed under the outsider's own project and run.
        string[] mixed =
        [
            run.Replace(project.ToString(), otherProject.ToString(), StringComparison.Ordinal),
            $"{otherRun}/screens/{screenId}",
        ];
        foreach (var url in mixed)
        {
            Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Get, url)).Status);
        }

        var consent = $"/api/v1/organizations/{owner.OrganizationId}/ai-consent";
        Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Put, consent, new { provider = "x" })).Status);
    }

    private static AiScreenResult Refused(decimal cost) =>
        new(null, "ai_refused", false, [FakeAnalysisServices.Execution("refused", cost)]);

    private static AiScreenResult Succeeded(int width, decimal cost) =>
        new(FakeAnalysisServices.CreateAnalysis(width), null, false, [FakeAnalysisServices.Execution("succeeded", cost)]);

    private static string Text(JsonNode node, string field) => node[field]?.ToString() ?? string.Empty;

    private static JsonObject Edit(JsonNode element, params (string Field, string Value)[] changes)
    {
        var body = new JsonObject();
        foreach (var field in new[] { "type", "name", "text", "bounds", "reviewStatus", "rowVersion" })
        {
            body[field] = element[field]?.DeepClone();
        }

        foreach (var (field, value) in changes)
        {
            body[field] = value;
        }

        return body;
    }

    private static async Task<JsonNode> ReadAsync(TestUser user, string url) =>
        (await user.SendAsync(HttpMethod.Get, url)).Json!;

    private static Task<ApiResult> TryStartAsync(TestUser user, Guid project, string mode) =>
        user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/analysis", new { mode });

    private static async Task<string> StartAsync(TestUser user, Guid project, string mode = "Local")
    {
        var result = await TryStartAsync(user, project, mode);
        Assert.Equal(202, result.Status);
        return $"/api/v1/projects/{project}/analysis/{result.Json!["id"]}";
    }

    private static async Task<string> StatusAsync(TestUser user, Guid project) =>
        Text(await ReadAsync(user, $"/api/v1/projects/{project}"), "status");

    private async Task<(TestUser User, Guid Project)> CreateProjectAsync(params int[] widths)
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        foreach (var width in widths)
        {
            Assert.Equal(201, (await user.UploadAsync(project, Samples.Png(width))).Status);
        }

        await _platform.DrainJobsAsync();
        return (user, project);
    }

    private async Task<(TestUser User, Guid Project)> CreateConsentedProjectAsync(params int[] widths)
    {
        Services.Provider = Provider;
        var created = await CreateProjectAsync(widths);
        var url = $"/api/v1/organizations/{created.User.OrganizationId}/ai-consent";
        var consent = await created.User.SendAsync(HttpMethod.Put, url, new { provider = Provider.Provider });
        Assert.Equal(204, consent.Status);
        return created;
    }

    /// <summary>Runs all jobs, skipping retry and dependency delays.</summary>
    private async Task FinishAsync()
    {
        for (var round = 0; round < 10; round++)
        {
            await _platform.WithDatabaseAsync(database => database.Jobs
                .Where(job => job.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(job => job.AvailableAtUtc, job => job.CreatedAtUtc),
                    Token));
            await _platform.DrainJobsAsync();
            if (!await _platform.WithDatabaseAsync(database =>
                database.Jobs.AnyAsync(job => job.Status == JobStatus.Queued, Token)))
            {
                return;
            }
        }

        Assert.Fail("Jobs did not finish.");
    }
}
