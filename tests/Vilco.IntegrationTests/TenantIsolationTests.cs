namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class TenantIsolationTests(PlatformFixture platform)
{
    [Fact]
    public async Task Another_tenant_cannot_reach_any_resource_by_id()
    {
        var owner = await platform.RegisterAsync("Owner");
        var outsider = await platform.RegisterAsync("Outsider");
        var projectId = await owner.CreateProjectAsync();
        var asset = await owner.UploadAsync(projectId, Samples.Png());
        var assetId = asset.Json!["id"]!.GetValue<Guid>();
        await platform.DrainJobsAsync();
        var jobs = await owner.SendAsync(HttpMethod.Get, $"/api/v1/projects/{projectId}/jobs");
        var jobId = jobs.Json!["items"]![0]!["id"]!.GetValue<Guid>();
        var project = $"/api/v1/projects/{projectId}";
        var organization = $"/api/v1/organizations/{owner.OrganizationId}";
        var update = new { name = "Stolen", generationScope = "Ui", rowVersion = "" };

        (HttpMethod Method, string Url, object? Body)[] attempts =
        [
            (HttpMethod.Get, project, null),
            (HttpMethod.Put, project, update),
            (HttpMethod.Post, $"{project}/archive", null),
            (HttpMethod.Get, $"{project}/activity", null),
            (HttpMethod.Get, $"{project}/jobs", null),
            (HttpMethod.Get, $"{project}/design-assets", null),
            (HttpMethod.Delete, $"{project}/design-assets/{assetId}", null),
            (HttpMethod.Post, $"{project}/design-assets/{assetId}/content-link", null),
            (HttpMethod.Get, $"/api/v1/jobs/{jobId}", null),
            (HttpMethod.Post, $"/api/v1/jobs/{jobId}/cancel", null),
            (HttpMethod.Get, $"{organization}/members", null),
            (HttpMethod.Post, $"{organization}/members", new { outsider.Email, role = "Owner" }),
            (HttpMethod.Put, $"{organization}/members/{owner.Id}", new { role = "Viewer" }),
            (HttpMethod.Delete, $"{organization}/members/{owner.Id}", null),
            (HttpMethod.Post, "/api/v1/projects", new { owner.OrganizationId, name = "Planted" }),
        ];
        foreach (var (method, url, body) in attempts)
        {
            var result = await outsider.SendAsync(method, url, body);
            Assert.True(result.Status == 404, $"{method} {url} returned {result.Status}");
        }

        Assert.Equal(404, (await outsider.UploadAsync(projectId, Samples.Png())).Status);
        var list = await outsider.SendAsync(
            HttpMethod.Get,
            $"/api/v1/projects?organizationId={owner.OrganizationId}");
        Assert.Equal(0, list.Json!["totalCount"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_asset_cannot_be_reached_through_a_different_project()
    {
        var owner = await platform.RegisterAsync("Owner");
        var attacker = await platform.RegisterAsync("Attacker");
        var projectId = await owner.CreateProjectAsync();
        var assetId = (await owner.UploadAsync(projectId, Samples.Png())).Json!["id"]!.GetValue<Guid>();
        await platform.DrainJobsAsync();
        var ownProjectId = await attacker.CreateProjectAsync();

        var link = await attacker.SendAsync(
            HttpMethod.Post,
            $"/api/v1/projects/{ownProjectId}/design-assets/{assetId}/content-link");
        var deletion = await attacker.SendAsync(
            HttpMethod.Delete,
            $"/api/v1/projects/{ownProjectId}/design-assets/{assetId}");
        Assert.Equal((404, 404), (link.Status, deletion.Status));
    }

    [Fact]
    public async Task Roles_limit_what_members_can_do()
    {
        var owner = await platform.RegisterAsync("Owner");
        var viewer = await platform.AddMemberAsync(owner, "Viewer");
        var member = await platform.AddMemberAsync(owner, "Member");
        var admin = await platform.AddMemberAsync(owner, "Admin");
        var projectId = await owner.CreateProjectAsync();
        var members = $"/api/v1/organizations/{owner.OrganizationId}/members";

        Assert.Equal(200, (await viewer.SendAsync(HttpMethod.Get, $"/api/v1/projects/{projectId}")).Status);
        Assert.Equal(403, (await viewer.UploadAsync(projectId, Samples.Png())).Status);
        Assert.Equal(201, (await member.UploadAsync(projectId, Samples.Png())).Status);
        Assert.Equal(403, (await member.SendAsync(HttpMethod.Post, $"/api/v1/projects/{projectId}/archive")).Status);
        Assert.Equal(
            403,
            (await member.SendAsync(HttpMethod.Put, $"{members}/{member.Id}", new { role = "Owner" })).Status);
        Assert.Equal(
            403,
            (await admin.SendAsync(HttpMethod.Put, $"{members}/{admin.Id}", new { role = "Owner" })).Status);
        Assert.Equal(403, (await admin.SendAsync(HttpMethod.Delete, $"{members}/{owner.Id}")).Status);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Delete, $"{members}/{viewer.Id}")).Status);
        Assert.Equal(404, (await viewer.SendAsync(HttpMethod.Get, $"/api/v1/projects/{projectId}")).Status);
        Assert.Equal(
            "last_owner",
            (await owner.SendAsync(HttpMethod.Delete, $"{members}/{owner.Id}")).Code);
    }

    [Fact]
    public async Task Accounts_with_unconfirmed_email_cannot_be_added()
    {
        var owner = await platform.RegisterAsync("Owner");
        var unconfirmed = await platform.RegisterAsync("Unconfirmed");
        var result = await owner.SendAsync(
            HttpMethod.Post,
            $"/api/v1/organizations/{owner.OrganizationId}/members",
            new { unconfirmed.Email, role = "Viewer" });
        Assert.Equal(400, result.Status);
    }
}
