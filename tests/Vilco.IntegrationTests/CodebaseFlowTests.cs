using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Codebases;
using Vilco.Domain.Jobs;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class CodebaseFlowTests : IAsyncLifetime
{
    private const string Package = """{"scripts":{"lint":"eslint","test":"vitest"}}""";

    private readonly PlatformFixture _platform;

    public CodebaseFlowTests(PlatformFixture platform)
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
    public async Task Code_is_imported_changed_reviewed_and_downloaded()
    {
        var (user, project) = await ImportAsync();
        var code = await GetAsync(user, $"/api/v1/projects/{project}/code");
        var current = code["current"]!;
        Assert.Equal(("Ready", "TypeScript"), (Text(current, "status"), Text(current["overview"]!["languages"]![0]!, "name")));
        Assert.Equal([".env"], current["overview"]!["withheld"]!.AsArray().Select(path => path!.ToString()));
        Assert.DoesNotContain(Services.CheckedFiles, file => file.Path == ".env");
        Assert.Contains(Services.CheckedFiles, file => file is { Path: "logo.png", IsBase64: true });

        var url = await StartAsync(user, project, "Say hello");
        Assert.Equal("Processing", await StatusAsync(user, project));
        Assert.Equal("project_busy", (await TryStartAsync(user, project, "More")).Code);
        await _platform.DrainJobsAsync();
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));

        // Passwords are named, but not shown. Existing tests are shown, but locked.
        var order = Assert.Single(Services.CodeOrders);
        Assert.Null(order.Locked.Single(file => file.Path == ".env").Content);
        Assert.NotNull(order.Locked.Single(file => file.Path == "src/index.test.ts").Content);
        Assert.DoesNotContain(order.Files, file => file.Content.Contains("hunter2", StringComparison.Ordinal));
        Assert.All(order.Files, file => Assert.DoesNotContain('\r', file.Content));

        var detail = await GetAsync(user, url);
        Assert.Equal(("Proposed", "false"), (Text(detail["change"]!, "status"), Text(detail["change"]!, "madeChecksWorse")));
        Assert.Equal(0.25m, detail["estimatedCostUsd"]!.GetValue<decimal>());
        var file = Assert.Single(detail["files"]!.AsArray())!;
        Assert.Equal(("src/index.ts", 1, 1), (Text(file, "path"), file["added"]!.GetValue<int>(), file["removed"]!.GetValue<int>()));

        var patch = await DownloadAsync(user, $"{url}/patch-link");
        Assert.Contains("+export const hello = \"hello\";\r\n", Encoding.UTF8.GetString(patch), StringComparison.Ordinal);
        var accepted = await user.SendAsync(HttpMethod.Post, $"{url}/accept");
        Assert.Equal((200, 2), (accepted.Status, accepted.Json!["number"]!.GetValue<int>()));
        Assert.Equal("change_decided", (await user.SendAsync(HttpMethod.Post, $"{url}/accept")).Code);

        var archive = await DownloadAsync(user, $"/api/v1/projects/{project}/code/versions/{accepted.Json["id"]}/download-link");
        using var zip = new ZipArchive(new MemoryStream(archive));
        Assert.Equal("export const hello = \"hello\";\r\n", Read(zip, "shop/src/index.ts"));
        Assert.Equal("PASSWORD=hunter2\n", Read(zip, "shop/.env"));
        Assert.Equal(6, zip.Entries.Count);
    }

    [Fact]
    public async Task Broken_checks_go_back_to_the_model_at_most_twice()
    {
        var (user, project) = await ImportAsync();
        Services.ChangeCode = order => FakeAnalysisServices.CodeAnswer(new EditorChange(
            "src/index.ts",
            "modified",
            order.Feedback is null ? "broken\n" : "fixed\n"));
        var url = await StartAsync(user, project, "Try");
        await _platform.DrainJobsAsync();
        var detail = await GetAsync(user, url);
        Assert.Equal((2, "false"), (detail["change"]!["attempt"]!.GetValue<int>(), Text(detail["change"]!, "madeChecksWorse")));
        Assert.Contains("expected hello", Services.CodeOrders[1].Feedback, StringComparison.Ordinal);
        Assert.DoesNotContain("old problem", Services.CodeOrders[1].Feedback!, StringComparison.Ordinal);
        Assert.Equal("broken\n", Services.CodeOrders[1].Files.Single(file => file.Path == "src/index.ts").Content);

        // It stops, and says so.
        Services.ChangeCode = order => FakeAnalysisServices.CodeAnswer(
            new EditorChange($"src/n{order.ChangedPaths.Count}.ts", "added", "broken\n"));
        Services.CodeOrders.Clear();
        url = await StartAsync(user, project, "Try again");
        await _platform.DrainJobsAsync();
        detail = await GetAsync(user, url);
        Assert.Equal(3, Services.CodeOrders.Count);
        Assert.Equal(("Proposed", "true"), (Text(detail["change"]!, "status"), Text(detail["change"]!, "madeChecksWorse")));
        Assert.Equal(3, detail["files"]!.AsArray().Count);
    }

    [Theory]
    [InlineData("ai_invalid_output", null)]
    [InlineData(null, "I am done.")]
    public async Task A_failed_repair_still_shows_the_last_change(string? failure, string? problem)
    {
        var (user, project) = await ImportAsync();
        Services.ChangeCode = order => order.Feedback is null
            ? FakeAnalysisServices.CodeAnswer(new EditorChange("src/index.ts", "modified", "broken\n"))
            : new CodeChangeAnswer("", [], problem, failure, false, []);
        var url = await StartAsync(user, project, "Try");
        await _platform.DrainJobsAsync();
        var detail = await GetAsync(user, url);
        Assert.Equal(("Proposed", "true"), (Text(detail["change"]!, "status"), Text(detail["change"]!, "madeChecksWorse")));
        Assert.Single(detail["files"]!.AsArray());
        Assert.Contains("+broken", Encoding.UTF8.GetString(await DownloadAsync(user, $"{url}/patch-link")), StringComparison.Ordinal);
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
    }

    [Theory]
    [InlineData("package.json", "{}")]
    [InlineData("src/index.test.ts", "")]
    [InlineData("../../escape.ts", "x")]
    [InlineData(".env", "x")]
    [InlineData("src/key.ts", "const key = \"AKIAIOSFODNN7EXAMPLE\";")]
    public async Task Hostile_answers_change_nothing(string path, string content)
    {
        var (user, project) = await ImportAsync();
        Services.ChangeCode = _ => FakeAnalysisServices.CodeAnswer(new EditorChange(path, "modified", content));
        var url = await StartAsync(user, project, "Try");
        await _platform.DrainJobsAsync();
        var detail = await GetAsync(user, url);
        Assert.Equal("Failed", Text(detail["change"]!, "status"));
        Assert.Empty(detail["files"]!.AsArray());
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
        Assert.Equal("change_decided", (await user.SendAsync(HttpMethod.Post, $"{url}/accept")).Code);
    }

    [Fact]
    public async Task Existing_tests_change_only_with_permission()
    {
        var (user, project) = await ImportAsync();
        Services.ChangeCode = _ => FakeAnalysisServices.CodeAnswer(
            new EditorChange("src/index.test.ts", "modified", "it.skip(\"x\", () => {});\n"));
        var url = await StartAsync(user, project, "Update the test", mayChangeTests: true);
        await _platform.DrainJobsAsync();
        var detail = await GetAsync(user, url);
        Assert.Equal("Proposed", Text(detail["change"]!, "status"));
        Assert.True(detail["files"]![0]!["isTest"]!.GetValue<bool>());
        Assert.Contains("it.skip", detail["suppressions"]![0]!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_model_that_cannot_help_says_why()
    {
        var (user, project) = await ImportAsync();
        Services.ChangeCode = _ => new CodeChangeAnswer("", [], "There is no cart.", null, false, []);
        var url = await StartAsync(user, project, "Change the cart");
        await _platform.DrainJobsAsync();
        Assert.Contains("There is no cart.", Text((await GetAsync(user, url))["change"]!, "failureSummary"), StringComparison.Ordinal);

        Services.ChangeCode = _ => throw new HttpRequestException("down");
        url = await StartAsync(user, project, "Again");
        await FinishAsync();
        Assert.Equal("Failed", Text((await GetAsync(user, url))["change"]!, "status"));
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
    }

    [Fact]
    public async Task Only_a_proposal_for_the_current_code_can_be_accepted()
    {
        var (user, project) = await ImportAsync();
        var first = await FinishChangeAsync(user, project);
        var second = await FinishChangeAsync(user, project);
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Post, $"{first}/accept")).Status);
        Assert.False((await GetAsync(user, second))["canAccept"]!.GetValue<bool>());
        Assert.Equal("code_moved_on", (await user.SendAsync(HttpMethod.Post, $"{second}/accept")).Code);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{second}/discard")).Status);
        var cancelled = await StartAsync(user, project, "Stop");
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, $"{cancelled}/cancel")).Status);
        await _platform.DrainJobsAsync();
        Assert.Equal("AnalysisReady", await StatusAsync(user, project));
        Assert.Equal("Cancelled", Text((await GetAsync(user, cancelled))["change"]!, "status"));
    }

    [Fact]
    public async Task Projects_without_npm_can_change_but_say_that_nothing_was_checked()
    {
        var (user, project) = await ImportAsync(("app.py", "print('hi')\n"));
        Services.ChangeCode = _ => FakeAnalysisServices.CodeAnswer(new EditorChange("app.py", "modified", "print('hello')\n"));
        var url = await StartAsync(user, project, "Say hello");
        await _platform.DrainJobsAsync();
        var detail = await GetAsync(user, url);
        Assert.Null(detail["change"]!["madeChecksWorse"]);
        Assert.Contains("npm", Text(detail, "noChecksReason"), StringComparison.Ordinal);
        Assert.Empty(detail["after"]!["checks"]!.AsArray());
        Assert.Empty(Services.CheckedFiles);
    }

    [Fact]
    public async Task Unusable_uploads_are_explained()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync(kind: "Code");
        Assert.Equal(415, (await UploadAsync(user, project, "no archive"u8.ToArray())).Status);
        Assert.Equal(202, (await UploadAsync(user, project, Zip(("../x.ts", "x")))).Status);
        await _platform.DrainJobsAsync();
        var version = (await GetAsync(user, $"/api/v1/projects/{project}/code"))["versions"]![0]!;
        Assert.Contains("not allowed", Text(version, "failureSummary"), StringComparison.Ordinal);
        Assert.Equal("Failed", await StatusAsync(user, project));
        await user.ConnectAiAsync();
        Assert.Equal("no_code", (await TryStartAsync(user, project, "x")).Code);

        var designs = await user.CreateProjectAsync();
        Assert.Equal("wrong_project_kind", (await UploadAsync(user, designs, Zip(("a.ts", "x")))).Code);
        Assert.Equal("wrong_project_kind", (await user.UploadAsync(project, Samples.Png())).Code);
    }

    [Fact]
    public async Task Another_tenant_cannot_reach_code_and_viewers_cannot_change_it()
    {
        var (owner, project) = await ImportAsync();
        var change = await FinishChangeAsync(owner, project);
        var version = Text((await GetAsync(owner, $"/api/v1/projects/{project}/code"))["current"]!, "id");
        var viewer = await _platform.AddMemberAsync(owner, "Viewer");
        var (outsider, own) = await ImportAsync();
        (HttpMethod Method, string Url, object? Body, int Viewer)[] requests =
        [
            (HttpMethod.Get, $"/api/v1/projects/{project}/code", null, 200),
            (HttpMethod.Post, $"/api/v1/projects/{project}/code/versions/{version}/download-link", null, 200),
            (HttpMethod.Post, $"/api/v1/projects/{project}/code/changes", new { request = "x" }, 403),
            (HttpMethod.Get, change, null, 200),
            (HttpMethod.Post, $"{change}/patch-link", null, 200),
            (HttpMethod.Post, $"{change}/accept", null, 403),
            (HttpMethod.Post, $"{change}/discard", null, 403),
            (HttpMethod.Post, $"{change}/cancel", null, 403),
        ];
        foreach (var (method, url, body, expected) in requests)
        {
            var statuses = ((await outsider.SendAsync(method, url, body)).Status, (await viewer.SendAsync(method, url, body)).Status);
            Assert.True(statuses == (404, expected), $"{method} {url} returned {statuses}");
        }

        Assert.Equal(404, (await UploadAsync(outsider, project, Zip(("a.ts", "x")))).Status);
        Assert.Equal(
            404,
            (await outsider.SendAsync(HttpMethod.Post, $"/api/v1/projects/{own}/code/versions/{version}/download-link")).Status);
    }

    [Fact]
    public async Task Deleting_the_project_removes_the_code()
    {
        var (user, project) = await ImportAsync();
        var url = await FinishChangeAsync(user, project);
        await user.SendAsync(HttpMethod.Post, $"{url}/accept");
        Assert.Equal(202, (await user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/delete", new { name = "Storefront" })).Status);
        await _platform.DrainJobsAsync();
        Assert.Equal(0, await _platform.WithDatabaseAsync(database => database.CodeVersions.CountAsync(row => row.ProjectId == project, Token)));
        Assert.Equal(0, await _platform.WithDatabaseAsync(database => database.CodeChanges.CountAsync(row => row.ProjectId == project, Token)));
        Assert.DoesNotContain(
            Directory.GetFiles(_platform.ObjectDirectory, "*", SearchOption.AllDirectories),
            path => path.Contains(project.ToString("N"), StringComparison.Ordinal));
    }

    private static string Text(JsonNode node, string field) => node[field]?.ToString() ?? string.Empty;

    private static async Task<JsonNode> GetAsync(TestUser user, string url) =>
        (await user.SendAsync(HttpMethod.Get, url)).Json!;

    private static async Task<string> StatusAsync(TestUser user, Guid project) =>
        Text(await GetAsync(user, $"/api/v1/projects/{project}"), "status");

    private static Task<ApiResult> TryStartAsync(TestUser user, Guid project, string request, bool mayChangeTests = false) =>
        user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/code/changes", new { request, mayChangeTests });

    private static async Task<string> StartAsync(TestUser user, Guid project, string request, bool mayChangeTests = false)
    {
        var result = await TryStartAsync(user, project, request, mayChangeTests);
        Assert.True(result.Status == 202, $"returned {result.Status}: {result.Json}");
        return $"/api/v1/code-changes/{result.Json!["id"]}";
    }

    private static Task<ApiResult> UploadAsync(TestUser user, Guid project, byte[] content)
    {
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        return user.SendAsync(
            HttpMethod.Post,
            $"/api/v1/projects/{project}/code",
            new MultipartFormDataContent { { file, "file", "shop.zip" } });
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var reader = new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    private static byte[] Zip(params (string Name, string Content)[] files)
    {
        var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var output = archive.CreateEntry(name).Open();
                output.Write(Encoding.Latin1.GetBytes(content));
            }
        }

        return buffer.ToArray();
    }

    private async Task<byte[]> DownloadAsync(TestUser user, string linkUrl)
    {
        var link = await user.SendAsync(HttpMethod.Post, linkUrl);
        var response = await _platform.CreateAnonymous().Client.GetAsync(Text(link.Json!, "url"), Token);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        return await response.Content.ReadAsByteArrayAsync(Token);
    }

    private async Task<string> FinishChangeAsync(TestUser user, Guid project)
    {
        var url = await StartAsync(user, project, "Say hello");
        await _platform.DrainJobsAsync();
        return url;
    }

    private async Task FinishAsync()
    {
        for (var round = 0; round < 4; round++)
        {
            await _platform.WithDatabaseAsync(database => database.Jobs
                .Where(job => job.Status == JobStatus.Queued)
                .ExecuteUpdateAsync(update => update.SetProperty(job => job.AvailableAtUtc, job => job.CreatedAtUtc), Token));
            await _platform.DrainJobsAsync();
        }
    }

    private async Task<(TestUser User, Guid Project)> ImportAsync(params (string Name, string Content)[] files)
    {
        var user = await _platform.RegisterAsync();
        await user.ConnectAiAsync();
        var project = await user.CreateProjectAsync(kind: "Code");
        var content = Zip(files.Length > 0
            ? files
            :
            [
                ("shop/package.json", Package), ("shop/package-lock.json", "{}"), ("shop/.env", "PASSWORD=hunter2\n"),
                ("shop/src/index.ts", "export const hello = \"hi\";\r\n"), ("shop/src/index.test.ts", "test\n"),
                ("shop/logo.png", "\u0089PNG\0"),
            ]);
        var upload = await UploadAsync(user, project, content);
        Assert.True(upload.Status == 202, $"returned {upload.Status}: {upload.Json}");
        await _platform.DrainJobsAsync();
        return (user, project);
    }
}
