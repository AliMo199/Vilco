using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vilco.Application.Common;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class ProjectAndUploadTests(PlatformFixture platform)
{
    [Fact]
    public async Task Verified_upload_can_be_opened_through_a_signed_link()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        var image = Samples.Png(1280, 720);

        var upload = await user.UploadAsync(projectId, image, "../../Home page.jpeg", "image/jpeg");
        Assert.Equal(201, upload.Status);
        Assert.Equal("Home page.png", upload.Json!["fileName"]!.ToString());
        Assert.Equal("image/png", upload.Json["mediaType"]!.ToString());
        Assert.Equal(1280, upload.Json["width"]!.GetValue<int>());
        Assert.Null(upload.Json["storageKey"]);

        var linkUrl = $"/api/v1/projects/{projectId}/design-assets/{upload.Json["id"]}/content-link";
        Assert.Equal("asset_not_ready", (await user.SendAsync(HttpMethod.Post, linkUrl)).Code);

        await platform.DrainJobsAsync();
        var link = await user.SendAsync(HttpMethod.Post, linkUrl);
        var url = link.Json!["url"]!.ToString();
        var visitor = platform.CreateAnonymous();
        var content = await visitor.Client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.Equal(image, await content.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal("nosniff", Assert.Single(content.Headers.GetValues("X-Content-Type-Options")));

        Assert.Equal(404, (await visitor.SendAsync(HttpMethod.Get, url[..^4] + "AAAA")).Status);
        var project = await user.SendAsync(HttpMethod.Get, $"/api/v1/projects/{projectId}");
        Assert.Equal("Uploading", project.Json!["status"]!.ToString());
    }

    [Fact]
    public async Task Dangerous_or_oversized_files_are_rejected_and_not_stored()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        var svg = Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'></svg>");

        Assert.Equal(415, (await user.UploadAsync(projectId, svg)).Status);
        Assert.Equal(415, (await user.UploadAsync(projectId, "PK\u0003\u0004"u8.ToArray())).Status);
        Assert.Equal(413, (await user.UploadAsync(projectId, Samples.Png(20_000, 10))).Status);
        Assert.Equal(413, (await user.UploadAsync(projectId, Samples.Png(11_000, 11_000))).Status);
        Assert.Equal(413, (await user.UploadAsync(projectId, Samples.Png(padding: 1_048_576))).Status);
        Assert.Equal(413, (await user.UploadAsync(projectId, Samples.Png(padding: 3_000_000))).Status);
        Assert.Equal(400, (await user.UploadAsync(projectId, [])).Status);

        var assets = await user.SendAsync(HttpMethod.Get, $"/api/v1/projects/{projectId}/design-assets");
        Assert.Equal(0, assets.Json!["totalCount"]!.GetValue<int>());
        Assert.Empty(StoredObjects(projectId));
    }

    [Fact]
    public async Task Parallel_uploads_succeed_and_identical_content_is_stored_once()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        var shared = Samples.Png();
        var uploads = Enumerable.Range(0, 6).Select(_ => user.UploadAsync(projectId, shared))
            .Concat(Enumerable.Range(0, 6).Select(_ => user.UploadAsync(projectId, Samples.Png())));

        var results = await Task.WhenAll(uploads);

        Assert.All(results, result => Assert.True(result.Status is 200 or 201, $"returned {result.Status}"));
        Assert.Single(results.Take(6), result => result.Status == 201);
        Assert.Single(results.Take(6).Select(result => result.Json!["id"]!.ToString()).Distinct());
        Assert.Equal(7, StoredObjects(projectId).Length);
    }

    [Fact]
    public async Task Failed_storage_leaves_no_asset_behind()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        await using var broken = platform.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IObjectStorage, BrokenStorage>()));
        var sameUser = new TestUser(broken.CreateClient(new WebApplicationFactoryClientOptions()));
        await sameUser.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { user.Email, PlatformFixture.Password });

        var upload = await sameUser.UploadAsync(projectId, Samples.Png());

        Assert.Equal((500, "unexpected_error"), (upload.Status, upload.Code));
        Assert.DoesNotContain("disk on fire", upload.Json!.ToString(), StringComparison.Ordinal);
        Assert.False(await platform.WithDatabaseAsync(database => database.DesignAssets.AnyAsync(
            asset => asset.ProjectId == projectId,
            TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task Deleting_an_asset_removes_its_content()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        var image = Samples.Png();
        var assetId = (await user.UploadAsync(projectId, image)).Json!["id"]!.ToString();
        await platform.DrainJobsAsync();
        var url = $"/api/v1/projects/{projectId}/design-assets/{assetId}";
        var link = (await user.SendAsync(HttpMethod.Post, $"{url}/content-link")).Json!["url"]!.ToString();

        Assert.Equal(204, (await user.SendAsync(HttpMethod.Delete, url)).Status);
        Assert.Equal(404, (await user.SendAsync(HttpMethod.Get, link)).Status);
        await platform.DrainJobsAsync();

        Assert.Empty(StoredObjects(projectId));
        Assert.Equal(201, (await user.UploadAsync(projectId, image)).Status);
    }

    [Fact]
    public async Task Stale_edits_and_archived_projects_are_refused()
    {
        var user = await platform.RegisterAsync();
        var projectId = await user.CreateProjectAsync();
        var url = $"/api/v1/projects/{projectId}";
        var rowVersion = (await user.SendAsync(HttpMethod.Get, url)).Json!["rowVersion"]!.ToString();
        var edit = new { name = "Renamed", description = "", generationScope = "Ui", rowVersion };

        Assert.Equal(200, (await user.SendAsync(HttpMethod.Put, url, edit)).Status);
        Assert.Equal("stale_version", (await user.SendAsync(HttpMethod.Put, url, edit)).Code);
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Post, $"{url}/archive")).Status);
        Assert.Equal("project_archived", (await user.UploadAsync(projectId, Samples.Png())).Code);
        Assert.Equal("invalid_transition", (await user.SendAsync(HttpMethod.Post, $"{url}/archive")).Code);

        var activity = await user.SendAsync(HttpMethod.Get, $"{url}/activity");
        Assert.Equal(3, activity.Json!["totalCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task Invalid_input_returns_problem_details_with_a_correlation_id()
    {
        var user = await platform.RegisterAsync();
        var blank = await user.SendAsync(HttpMethod.Post, "/api/v1/projects", new { user.OrganizationId, name = " " });
        Assert.Equal(400, blank.Status);
        Assert.NotNull(blank.Json!["errors"]!["name"]);
        Assert.Equal(
            Assert.Single(blank.Response.Headers.GetValues("X-Correlation-Id")),
            blank.Json["correlationId"]!.ToString());
        Assert.Equal("nosniff", Assert.Single(blank.Response.Headers.GetValues("X-Content-Type-Options")));

        var badEnum = await user.SendAsync(
            HttpMethod.Post,
            "/api/v1/projects",
            new { user.OrganizationId, name = "X", generationScope = "Everything" });
        Assert.Equal((400, "malformed_request"), (badEnum.Status, badEnum.Code));
    }

    [Fact]
    public async Task Health_and_openapi_are_available()
    {
        var visitor = platform.CreateAnonymous();
        Assert.Equal(200, (await visitor.SendAsync(HttpMethod.Get, "/health/live")).Status);
        Assert.Equal(200, (await visitor.SendAsync(HttpMethod.Get, "/health/ready")).Status);
        var document = await visitor.SendAsync(HttpMethod.Get, "/openapi/v1.json");
        Assert.NotNull(document.Json!["paths"]!["/api/v1/projects/{projectId}/design-assets"]!["post"]);
    }

    private string[] StoredObjects(Guid projectId)
    {
        var directories = Directory.Exists(platform.ObjectDirectory)
            ? Directory.GetDirectories(platform.ObjectDirectory, projectId.ToString("N"), SearchOption.AllDirectories)
            : [];
        return [.. directories.SelectMany(path => Directory.GetFiles(path, "*", SearchOption.AllDirectories))];
    }

    private sealed class BrokenStorage : IObjectStorage
    {
        public Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken) =>
            throw new IOException("disk on fire");

        public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken) =>
            throw new IOException("disk on fire");

        public Task DeleteAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeletePrefixAsync(string prefix, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CheckAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
