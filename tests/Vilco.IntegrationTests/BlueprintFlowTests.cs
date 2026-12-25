using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Analysis;
using Vilco.Domain.Jobs;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class BlueprintFlowTests : IAsyncLifetime
{
    private readonly PlatformFixture _platform;

    public BlueprintFlowTests(PlatformFixture platform)
    {
        _platform = platform;
        platform.Analysis.Reset();

        // Screen 1000 is a form with a Go button. Screen 1001 is a list with the same button.
        platform.Analysis.ChangeObservation = observation => observation with
        {
            LocalAnalysis = observation.LocalAnalysis with
            {
                Elements =
                [
                    .. observation.LocalAnalysis.Elements,
                    observation.Observations.Width == 1000
                        ? new ElementData("email", "input", "Email", null, new(0.2, 0.4, 0.3, 0.1), "card", [], "inferred", "low")
                        : new ElementData("rows", "table", "Rows", null, new(0.2, 0.4, 0.3, 0.1), "card", [], "inferred", "low"),
                ],
            },
        };
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _platform.DrainJobsAsync();

    public ValueTask DisposeAsync()
    {
        _platform.Analysis.Reset();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Answers_lead_to_an_approved_blueprint_that_cannot_change()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var questions = await RefreshAsync(user, project);
        Assert.Equal(5, questions.Count);
        Assert.Equal("NeedsInput", await StatusAsync(user, project));

        // Building before every question is answered works, but approving does not.
        var early = await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        Assert.Contains(Issues(early), issue => issue.Code == "open_question");
        var refused = await user.SendAsync(HttpMethod.Post, $"{Url(project, early)}/approve", Hash(early));
        Assert.Equal("blueprint_invalid", refused.Code);

        await AnswerAllAsync(user, project);
        var draft = await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        Assert.DoesNotContain(Issues(draft), issue => issue.Severity == "Error");
        Assert.Equal("BlueprintReview", await StatusAsync(user, project));

        // Edit: rename a record field and change an address.
        var edit = CreateEdit(draft);
        edit["dataModel"]!["entities"]![0]!["fields"]![0]!["required"] = true;
        edit["routes"]![1]!["path"] = "/clients";
        var save = new { edit, rowVersion = Text(draft["version"]!, "rowVersion") };
        var saved = await SendAsync(user, HttpMethod.Put, UrlPart(project, draft), save, 200);
        Assert.Equal("/clients", Text(saved["document"]!["screens"]![1]!, "route"));
        Assert.Equal("stale_version", (await user.SendAsync(HttpMethod.Put, Url(project, draft), save)).Code);

        // The approval must name the content that was reviewed.
        Assert.Equal("stale_version", (await user.SendAsync(HttpMethod.Post, $"{Url(project, draft)}/approve", Hash(draft))).Code);
        var approved = await SendAsync(user, HttpMethod.Post, $"{UrlPart(project, saved)}/approve", Hash(saved), 200);
        Assert.Equal("Approved", Text(approved["version"]!, "status"));
        Assert.Equal("BlueprintApproved", await StatusAsync(user, project));

        var locked = new { edit, rowVersion = Text(approved["version"]!, "rowVersion") };
        Assert.Equal("blueprint_locked", (await user.SendAsync(HttpMethod.Put, Url(project, approved), locked)).Code);
        var id = Guid.Parse(Text(approved["version"]!, "id"));
        FormattableString[] statements =
        [
            $"UPDATE BlueprintVersions SET ContentHash = 'x' WHERE Id = {id}",
            $"DELETE FROM BlueprintVersions WHERE Id = {id}",
        ];
        foreach (var statement in statements)
        {
            var blocked = await Assert.ThrowsAsync<SqlException>(() => _platform.WithDatabaseAsync(database =>
                database.Database.ExecuteSqlAsync(statement, Token)));
            Assert.Equal(51000, blocked.Number);
        }

        // A revision starts from the approved content and leaves it alone.
        var revision = await SendAsync(user, HttpMethod.Post, $"{UrlPart(project, approved)}/revise", null, 201);
        Assert.Equal(3, revision["version"]!["versionNumber"]!.GetValue<int>());
        var renamed = CreateEdit(revision);
        renamed["application"]!["name"] = "Renamed";
        await SendAsync(
            user,
            HttpMethod.Put,
            UrlPart(project, revision),
            new { edit = renamed, rowVersion = Text(revision["version"]!, "rowVersion") },
            200);
        var changes = await SendAsync(
            user,
            HttpMethod.Get,
            $"{UrlPart(project, revision)}/changes?against={id}",
            null,
            200);
        var change = Assert.Single(changes.AsArray())!;
        Assert.Equal(("application", "name"), (Text(change, "section"), change["fields"]![0]!.ToString()));
        var unchanged = await SendAsync(user, HttpMethod.Get, UrlPart(project, approved), null, 200);
        Assert.Equal(approved["document"]!.ToJsonString(), unchanged["document"]!.ToJsonString());

        var events = await _platform.WithDatabaseAsync(database => database.OutboxMessages
            .CountAsync(message => message.ProjectId == project && message.Type == "BlueprintApproved", Token));
        Assert.Equal(1, events);
    }

    [Fact]
    public async Task Altered_content_is_detected()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var draft = await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        var hash = Text(draft["version"]!, "contentHash");
        var file = Directory.GetFiles(_platform.ObjectDirectory, $"{hash}.json", SearchOption.AllDirectories).Single();
        var content = await File.ReadAllTextAsync(file, Token);
        await File.WriteAllTextAsync(file, content.Replace("Storefront", "Tampered", StringComparison.Ordinal), Token);

        Assert.Equal(500, (await user.SendAsync(HttpMethod.Get, Url(project, draft))).Status);
        Assert.Equal(500, (await user.SendAsync(HttpMethod.Post, $"{Url(project, draft)}/approve", Hash(draft))).Status);
    }

    [Fact]
    public async Task Answers_become_requirements_with_history_and_survive_a_new_analysis()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var access = (await RefreshAsync(user, project)).Single(question => Text(question, "prompt") == "Who may use it?");
        var url = $"/api/v1/projects/{project}/questions/{access["id"]}/answer";
        var first = await user.SendAsync(HttpMethod.Put, url, new { value = "public", rowVersion = Text(access, "rowVersion") });
        Assert.Equal("Answered", Text(first.Json!, "status"));
        Assert.Equal(400, (await user.SendAsync(HttpMethod.Put, url, new { value = "root", rowVersion = Text(first.Json!, "rowVersion") })).Status);
        var second = await user.SendAsync(HttpMethod.Put, url, new { value = (string?)null, rowVersion = Text(first.Json!, "rowVersion") });
        Assert.Equal("Undecided", Text(second.Json!, "status"));
        await user.SendAsync(HttpMethod.Put, url, new { value = "signed_in", rowVersion = Text(second.Json!, "rowVersion") });

        var requirement = Assert.Single((await GetAsync(user, $"{project}/requirements")).AsArray())!;
        Assert.Equal(("REQ-1", "UserConfirmed"), (Text(requirement, "key"), Text(requirement, "evidenceStatus")));
        Assert.Contains("Signed-in people", Text(requirement, "title"), StringComparison.Ordinal);
        var history = await GetAsync(user, $"{project}/requirements/{requirement["id"]}/history");
        Assert.Equal(3, history.AsArray().Count);

        await AnswerAllAsync(user, project);
        await AnalyzeAsync(user, project);
        var again = await RefreshAsync(user, project);
        Assert.All(again, question => Assert.Equal("Answered", Text(question, "status")));
    }

    [Fact]
    public async Task Answers_that_point_to_a_removed_screen_are_asked_again()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var questions = await RefreshAsync(user, project);
        var action = questions.Single(question => Text(question, "prompt").Contains("“Go”", StringComparison.Ordinal));
        var navigate = action["options"]!.AsArray()
            .Select(option => Text(option!, "value"))
            .First(value => value.StartsWith("navigate:", StringComparison.Ordinal));
        await AnswerAsync(user, project, action, navigate);

        await AnalyzeAsync(user, project);

        action = (await RefreshAsync(user, project)).Single(question => Text(question, "prompt").Contains("“Go”", StringComparison.Ordinal));
        Assert.Equal("Open", Text(action, "status"));
        var requirement = Assert.Single((await GetAsync(user, $"{project}/requirements")).AsArray())!;
        Assert.Equal("Rejected", Text(requirement, "reviewStatus"));
    }

    [Fact]
    public async Task Requirements_can_be_added_and_edited_by_hand()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var body = new { title = "Works on phones", type = "NonFunctional", priority = "High", reviewStatus = "Accepted" };
        var created = await SendAsync(user, HttpMethod.Post, $"{project}/requirements", body, 201);
        var url = $"/api/v1/projects/{project}/requirements/{created["id"]}";
        var update = new { title = "Works offline", type = "Constraint", priority = "Low", reviewStatus = "Accepted", rowVersion = Text(created, "rowVersion") };
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Put, url, update)).Status);
        Assert.Equal("stale_version", (await user.SendAsync(HttpMethod.Put, url, update)).Code);
        Assert.Equal(400, (await user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/requirements", new { title = "" })).Status);

        var draft = await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        Assert.Contains(draft["document"]!["requirements"]!.AsArray(), item => Text(item!, "title") == "Works offline");
    }

    [Fact]
    public async Task Rejected_elements_stay_out_of_the_blueprint()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        var runId = (await GetAsync(user, $"{project}/analysis"))["items"]![0]!["id"];
        var screens = (await GetAsync(user, $"{project}/analysis/{runId}"))["screens"]!.AsArray();
        var formId = screens.Single(screen => Text(screen!, "name") == "Screen 1000")!["id"];
        var screenUrl = $"{project}/analysis/{runId}/screens/{formId}";
        var card = (await GetAsync(user, screenUrl))["elements"]![0]!.AsObject();
        card["reviewStatus"] = "Rejected";
        await SendAsync(user, HttpMethod.Put, $"{screenUrl}/elements/{card["id"]}", Pick(card), 200);

        var draft = await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        var components = draft["document"]!["components"]!.AsArray();
        Assert.DoesNotContain(components, component => Text(component!, "id") == Text(card, "id"));
        Assert.DoesNotContain(components, component => Text(component!, "parentId") == Text(card, "id"));
        Assert.DoesNotContain(Issues(draft), issue => issue.Code is "invalid_hierarchy" or "broken_reference");
    }

    [Fact]
    public async Task Parallel_builds_never_share_a_version_number()
    {
        var (user, project) = await CreateAnalyzedProjectAsync();
        await SendAsync(user, HttpMethod.Post, $"{project}/blueprints", null, 201);
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/blueprints")));
        Assert.All(results, result => Assert.True(result.Status is 201 or 409, $"returned {result.Status}"));

        var versions = (await GetAsync(user, $"{project}/blueprints")).AsArray();
        Assert.Single(versions, version => Text(version!, "status") == "Draft");
        Assert.Equal(versions.Count, versions.Select(version => Text(version!, "versionNumber")).Distinct().Count());
    }

    [Fact]
    public async Task Blueprint_needs_an_analysis()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        Assert.Equal("no_analysis", (await user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/blueprints")).Code);
        Assert.Equal("no_analysis", (await user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/questions/refresh")).Code);
    }

    [Fact]
    public async Task Another_tenant_cannot_read_or_change_requirements_or_blueprints()
    {
        var (owner, project) = await CreateAnalyzedProjectAsync();
        await AnswerAllAsync(owner, project);
        var draft = await SendAsync(owner, HttpMethod.Post, $"{project}/blueprints", null, 201);
        var question = (await RefreshAsync(owner, project))[0];
        var requirement = (await GetAsync(owner, $"{project}/requirements"))[0]!;
        var (outsider, otherProject) = await CreateAnalyzedProjectAsync();
        var viewer = await _platform.AddMemberAsync(owner, "Viewer");
        var root = $"/api/v1/projects/{project}";
        var version = Url(project, draft);

        (HttpMethod Method, string Url, object? Body)[] changes =
        [
            (HttpMethod.Post, $"{root}/questions/refresh", null),
            (HttpMethod.Put, $"{root}/questions/{question["id"]}/answer", new { rowVersion = "" }),
            (HttpMethod.Post, $"{root}/requirements", new { title = "X", type = "Functional", priority = "Low", reviewStatus = "Accepted" }),
            (HttpMethod.Put, $"{root}/requirements/{requirement["id"]}", new { title = "X", type = "Functional", priority = "Low", reviewStatus = "Accepted" }),
            (HttpMethod.Post, $"{root}/blueprints", null),
            (HttpMethod.Put, version, new { edit = CreateEdit(draft), rowVersion = "" }),
            (HttpMethod.Post, $"{version}/approve", Hash(draft)),
            (HttpMethod.Post, $"{version}/revise", null),
        ];
        foreach (var (method, url, body) in changes)
        {
            var statuses = ((await outsider.SendAsync(method, url, body)).Status, (await viewer.SendAsync(method, url, body)).Status);
            Assert.True(statuses == (404, 403), $"{method} {url} returned {statuses}");
        }

        var versionId = Text(draft["version"]!, "id");
        string[] reads =
        [
            $"{root}/questions", $"{root}/requirements", $"{root}/requirements/{requirement["id"]}/history",
            $"{root}/blueprints", version, $"{version}/changes?against={versionId}",
        ];
        foreach (var url in reads)
        {
            Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Get, url)).Status);
            Assert.Equal(200, (await viewer.SendAsync(HttpMethod.Get, url)).Status);
        }

        // The owner's IDs under the outsider's own project.
        var own = await SendAsync(outsider, HttpMethod.Post, $"{otherProject}/blueprints", null, 201);
        string[] mixed =
        [
            $"/api/v1/projects/{otherProject}/blueprints/{versionId}",
            $"{Url(otherProject, own)}/changes?against={versionId}",
            $"/api/v1/projects/{otherProject}/requirements/{requirement["id"]}/history",
        ];
        foreach (var url in mixed)
        {
            Assert.Equal(404, (await outsider.SendAsync(HttpMethod.Get, url)).Status);
        }
    }

    private static string Text(JsonNode node, string field) => node[field]?.ToString() ?? string.Empty;

    private static string UrlPart(Guid project, JsonNode detail) => $"{project}/blueprints/{detail["version"]!["id"]}";

    private static string Url(Guid project, JsonNode detail) => $"/api/v1/projects/{UrlPart(project, detail)}";

    private static object Hash(JsonNode detail) => new { contentHash = Text(detail["version"]!, "contentHash") };

    private static IEnumerable<(string Severity, string Code)> Issues(JsonNode detail) =>
        detail["issues"]!.AsArray().Select(issue => (Text(issue!, "severity"), Text(issue!, "code")));

    private static JsonObject Pick(JsonObject element)
    {
        var body = new JsonObject();
        foreach (var field in new[] { "type", "name", "text", "bounds", "reviewStatus", "rowVersion" })
        {
            body[field] = element[field]?.DeepClone();
        }

        return body;
    }

    private static JsonObject CreateEdit(JsonNode detail)
    {
        var document = detail["document"]!;
        return new JsonObject
        {
            ["application"] = document["application"]!.DeepClone(),
            ["scope"] = document["target"]!["scope"]!.DeepClone(),
            ["routes"] = document["routes"]!.DeepClone(),
            ["dataModel"] = document["dataModel"]!.DeepClone(),
            ["api"] = document["api"]!.DeepClone(),
        };
    }

    private static async Task<JsonNode> SendAsync(TestUser user, HttpMethod method, string path, object? body, int status)
    {
        var result = await user.SendAsync(method, $"/api/v1/projects/{path}", body);
        Assert.True(result.Status == status, $"{method} {path} returned {result.Status}: {result.Json}");
        return result.Json!;
    }

    private static Task<JsonNode> GetAsync(TestUser user, string path) => SendAsync(user, HttpMethod.Get, path, null, 200);

    private static async Task<string> StatusAsync(TestUser user, Guid project) =>
        Text(await GetAsync(user, project.ToString()), "status");

    private static async Task<List<JsonNode>> RefreshAsync(TestUser user, Guid project) =>
        [.. (await SendAsync(user, HttpMethod.Post, $"{project}/questions/refresh", null, 200)).AsArray().Select(item => item!)];

    private static Task<JsonNode> AnswerAsync(TestUser user, Guid project, JsonNode question, string value) => SendAsync(
        user,
        HttpMethod.Put,
        $"{project}/questions/{question["id"]}/answer",
        new { value, text = "Customer", rowVersion = Text(question, "rowVersion") },
        200);

    /// <summary>Picks the first option that does not depend on a screen ID.</summary>
    private static async Task AnswerAllAsync(TestUser user, Guid project)
    {
        foreach (var question in await RefreshAsync(user, project))
        {
            var value = question["options"]!.AsArray()
                .Select(option => Text(option!, "value"))
                .First(option => !option.StartsWith("navigate:", StringComparison.Ordinal));
            await AnswerAsync(user, project, question, value);
        }
    }

    private async Task<(TestUser User, Guid Project)> CreateAnalyzedProjectAsync()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        await user.UploadAsync(project, Samples.Png(1000));
        await user.UploadAsync(project, Samples.Png(1001));
        await _platform.DrainJobsAsync();
        await AnalyzeAsync(user, project);
        return (user, project);
    }

    private async Task AnalyzeAsync(TestUser user, Guid project)
    {
        await SendAsync(user, HttpMethod.Post, $"{project}/analysis", new { mode = "Local" }, 202);
        for (var round = 0; round < 5; round++)
        {
            await _platform.WithDatabaseAsync(database => database.Jobs
                .Where(job => job.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(
                    update => update.SetProperty(job => job.AvailableAtUtc, job => job.CreatedAtUtc),
                    Token));
            await _platform.DrainJobsAsync();
        }

        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
    }
}
