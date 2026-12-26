using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Vilco.Application.Common;
using Vilco.Domain.DesignAssets;
using Vilco.Domain.Operations;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class UsageAndDeletionTests : IAsyncLifetime
{
    private readonly PlatformFixture _platform;

    public UsageAndDeletionTests(PlatformFixture platform)
    {
        _platform = platform;
        platform.Analysis.Reset();
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _platform.DrainJobsAsync();

    public ValueTask DisposeAsync()
    {
        _platform.Quotas = new();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Parallel_requests_cannot_share_the_last_free_project()
    {
        _platform.Quotas = new() { MaxProjects = 2 };
        var user = await _platform.RegisterAsync();
        await user.CreateProjectAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => CreateProjectAsync(user)));
        Assert.Single(results, result => result.Status == 201);
        Assert.All(results, result => Assert.Contains(result.Status, new[] { 201, 409 }));
        Assert.Equal("quota_exceeded", (await CreateProjectAsync(user)).Code);
        Assert.Equal(201, (await CreateProjectAsync(await _platform.RegisterAsync())).Status);
    }

    [Fact]
    public async Task Uploads_stop_at_the_storage_limit()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        var image = Samples.Png(padding: 1000);
        _platform.Quotas = new() { MaxStorageBytes = image.Length + 50 };
        var first = await user.UploadAsync(project, image);
        Assert.Equal(201, first.Status);
        Assert.Equal("quota_exceeded", (await user.UploadAsync(project, Samples.Png())).Code);

        // Sending the same file again needs no space, and deleting it frees some.
        Assert.Equal(200, (await user.UploadAsync(project, image)).Status);
        await user.SendAsync(HttpMethod.Delete, $"/api/v1/projects/{project}/design-assets/{first.Json!["id"]}");
        Assert.Equal(201, (await user.UploadAsync(project, Samples.Png())).Status);
    }

    [Fact]
    public async Task Generations_are_counted_and_limited()
    {
        var (user, project, version) = await _platform.CreateApprovedProjectAsync();
        var (_, second, secondVersion) = await _platform.CreateApprovedProjectAsync(user);
        _platform.Quotas = new() { MaxRunningGenerations = 1, MaxGenerationsPerMonth = 2 };
        Assert.Equal(202, (await GenerateAsync(user, project, version)).Status);
        var waiting = await GenerateAsync(user, second, secondVersion);
        Assert.Equal("quota_exceeded", waiting.Code);
        Assert.Contains("at the same time", waiting.Json!["detail"]!.ToString(), StringComparison.Ordinal);
        await _platform.DrainJobsAsync();
        Assert.Equal(202, (await GenerateAsync(user, second, secondVersion)).Status);
        await _platform.DrainJobsAsync();
        Assert.Contains(
            "this month",
            (await GenerateAsync(user, project, version)).Json!["detail"]!.ToString(),
            StringComparison.Ordinal);

        var usage = await ReadUsageAsync(user);
        Assert.Equal((2m, 2m, 2m), (usage["projects"], usage["generations"], usage["analyzed_screens"]));
        Assert.True(usage["storage_bytes"] > 0);
        Assert.True(usage["build_minutes"] > 0);
        var records = await _platform.WithDatabaseAsync(database => database.UsageRecords
            .Where(record => record.OrganizationId == user.OrganizationId)
            .Select(record => record.UserId)
            .ToListAsync(Token));
        Assert.All(records, userId => Assert.Equal(user.Id, userId));
    }

    [Fact]
    public async Task Usage_is_visible_to_members_only()
    {
        var owner = await _platform.RegisterAsync();
        var url = $"/api/v1/organizations/{owner.OrganizationId}/usage";
        Assert.Equal(200, (await (await _platform.AddMemberAsync(owner, "Member")).SendAsync(HttpMethod.Get, url)).Status);
        Assert.Equal(403, (await (await _platform.AddMemberAsync(owner, "Viewer")).SendAsync(HttpMethod.Get, url)).Status);
        Assert.Equal(404, (await (await _platform.RegisterAsync()).SendAsync(HttpMethod.Get, url)).Status);
    }

    [Fact]
    public async Task Deleted_project_disappears_at_once_and_leaves_nothing_behind()
    {
        var (user, project, version) = await _platform.CreateApprovedProjectAsync();
        var (_, kept, _) = await _platform.CreateApprovedProjectAsync(user);
        var generation = await GenerateAsync(user, project, version);
        await _platform.DrainJobsAsync();
        var link = await user.SendAsync(HttpMethod.Post, $"/api/v1/generation-jobs/{generation.Json!["id"]}/archive-link");
        var url = link.Json!["url"]!.ToString();
        Assert.NotEmpty(FindFiles(project));

        Assert.Equal(400, (await DeleteAsync(user, project, "storefront")).Status);
        Assert.Equal(202, (await DeleteAsync(user, project, "Storefront")).Status);
        Assert.Equal(404, (await user.SendAsync(HttpMethod.Get, $"/api/v1/projects/{project}")).Status);
        Assert.Equal(404, (await user.SendAsync(HttpMethod.Get, $"/api/v1/generation-jobs/{generation.Json!["id"]}")).Status);
        Assert.Equal(1, (await user.SendAsync(HttpMethod.Get, "/api/v1/projects")).Json!["totalCount"]!.GetValue<int>());
        await _platform.DrainJobsAsync();

        Assert.Equal(404, (await _platform.CreateAnonymous().SendAsync(HttpMethod.Get, url)).Status);
        Assert.Empty(FindFiles(project));
        Assert.NotEmpty(FindFiles(kept));
        Assert.Empty(await FindTablesWithAsync(project));
        Assert.NotEmpty(await FindTablesWithAsync(kept));
        Assert.Equal(200, (await user.SendAsync(HttpMethod.Get, $"/api/v1/projects/{kept}")).Status);
        Assert.Equal(1m, (await ReadUsageAsync(user))["generations"]);
    }

    [Fact]
    public async Task Approved_blueprints_of_a_live_project_cannot_be_deleted_directly()
    {
        var (_, _, version) = await _platform.CreateApprovedProjectAsync();
        var id = Guid.Parse(version);
        await Assert.ThrowsAsync<SqlException>(() => _platform.WithDatabaseAsync(database =>
            database.BlueprintVersions.Where(row => row.Id == id).ExecuteDeleteAsync(Token)));
    }

    [Fact]
    public async Task Projects_are_deleted_by_admins_and_only_when_idle()
    {
        var (owner, project, version) = await _platform.CreateApprovedProjectAsync();
        var member = await _platform.AddMemberAsync(owner, "Member");
        Assert.Equal(403, (await DeleteAsync(member, project, "Storefront")).Status);
        Assert.Equal(404, (await DeleteAsync(await _platform.RegisterAsync(), project, "Storefront")).Status);
        await GenerateAsync(owner, project, version);
        Assert.Equal("project_busy", (await DeleteAsync(owner, project, "Storefront")).Code);
        await _platform.DrainJobsAsync();
        Assert.Equal(202, (await DeleteAsync(owner, project, "Storefront")).Status);
        await _platform.DrainJobsAsync();
    }

    [Fact]
    public async Task Maintenance_finishes_what_a_purge_missed_and_removes_old_records()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        await DeleteAsync(user, project, "Storefront");
        await _platform.DrainJobsAsync();

        // An upload that was accepted just before the deletion saves its row afterwards.
        await _platform.WithDatabaseAsync(async database =>
        {
            database.DesignAssets.Add(DesignAsset.Create(
                Guid.CreateVersion7(), project, "late.png", "image/png", 1, new string('a', 64), "late", 1, 1, user.Id, DateTime.UtcNow));
            foreach (var (action, days) in new[] { ("old", 400), ("recent", 300) })
            {
                database.AuditEvents.Add(new AuditEvent
                {
                    Action = action,
                    ResourceType = "test",
                    ResourceId = project,
                    CorrelationId = "test",
                    OccurredAtUtc = DateTime.UtcNow.AddDays(-days),
                });
            }

            return await database.SaveChangesAsync(Token);
        });
        var finishedJobs = await CountJobsAsync(project);
        await _platform.WithDatabaseAsync(database => database.Jobs
            .Where(job => job.ProjectId == project)
            .ExecuteUpdateAsync(update => update.SetProperty(job => job.CompletedAtUtc, DateTime.UtcNow.AddDays(-40)), Token));

        await using (var scope = _platform.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<MaintenanceService>().RunAsync(Token);
            Assert.True(result.Jobs >= finishedJobs);
            Assert.Equal(1, result.RestartedPurges);
        }

        await _platform.DrainJobsAsync();
        Assert.Equal(1, await CountJobsAsync(project));
        Assert.Empty(await FindTablesWithAsync(project));
        var audit = await _platform.WithDatabaseAsync(database => database.AuditEvents
            .Where(entry => entry.ResourceId == project && entry.ResourceType == "test")
            .Select(entry => entry.Action)
            .ToListAsync(Token));
        Assert.Equal(["recent"], audit);
    }

    [Fact]
    public async Task Owner_deletes_an_organization_with_its_projects()
    {
        var owner = await _platform.RegisterAsync("Acme");
        var admin = await _platform.AddMemberAsync(owner, "Admin");
        var project = await owner.CreateProjectAsync();
        await owner.UploadAsync(project, Samples.Png());
        var url = $"/api/v1/organizations/{owner.OrganizationId}/delete";
        Assert.Equal(403, (await admin.SendAsync(HttpMethod.Post, url, new { name = "Acme org" })).Status);
        Assert.Equal(400, (await owner.SendAsync(HttpMethod.Post, url, new { name = "Acme" })).Status);
        Assert.Equal(202, (await owner.SendAsync(HttpMethod.Post, url, new { name = "Acme org" })).Status);
        await _platform.DrainJobsAsync();

        Assert.Empty((await owner.SendAsync(HttpMethod.Get, "/api/v1/organizations")).Json!.AsArray());
        Assert.Equal(404, (await admin.SendAsync(HttpMethod.Get, $"/api/v1/projects/{project}")).Status);
        Assert.Empty(FindFiles(project));
        Assert.Empty(await FindTablesWithAsync(project));
    }

    [Fact]
    public async Task Deleted_account_leaves_no_personal_data()
    {
        var owner = await _platform.RegisterAsync("Ada Example");
        var other = await _platform.AddMemberAsync(owner, "Member");
        const string url = "/api/v1/auth/delete-account";
        Assert.Equal(400, (await owner.SendAsync(HttpMethod.Post, url, new { password = "wrong password" })).Status);
        var blocked = await owner.SendAsync(HttpMethod.Post, url, new { PlatformFixture.Password });
        Assert.Equal("last_owner", blocked.Code);

        await owner.SendAsync(
            HttpMethod.Put,
            $"/api/v1/organizations/{owner.OrganizationId}/members/{other.Id}",
            new { role = "Owner" });
        Assert.Equal(204, (await owner.SendAsync(HttpMethod.Post, url, new { PlatformFixture.Password })).Status);

        Assert.Equal(401, (await owner.SendAsync(HttpMethod.Get, "/api/v1/auth/me")).Status);
        var login = await _platform.CreateAnonymous().SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { owner.Email, PlatformFixture.Password });
        Assert.Equal(401, login.Status);
        var row = await _platform.WithDatabaseAsync(database => database.Users.SingleAsync(user => user.Id == owner.Id, Token));
        Assert.Equal((null, "Deleted user", null), (row.Email, row.DisplayName, row.PasswordHash));
        var members = await other.SendAsync(HttpMethod.Get, $"/api/v1/organizations/{owner.OrganizationId}/members");
        Assert.Equal(other.Id.ToString(), Assert.Single(members.Json!.AsArray())!["userId"]!.ToString());

        // The address is free again.
        var again = await _platform.CreateAnonymous().SendAsync(HttpMethod.Post, "/api/v1/auth/register", new
        {
            owner.Email,
            PlatformFixture.Password,
            DisplayName = "Someone else",
        });
        Assert.Equal(200, again.Status);
    }

    [Fact]
    public async Task Last_person_takes_the_organization_along()
    {
        var user = await _platform.RegisterAsync();
        var project = await user.CreateProjectAsync();
        await user.UploadAsync(project, Samples.Png());
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, "/api/v1/auth/delete-account", new { PlatformFixture.Password })).Status);
        await _platform.DrainJobsAsync();
        Assert.Empty(FindFiles(project));
        Assert.Empty(await FindTablesWithAsync(project));
    }

    private static Task<ApiResult> CreateProjectAsync(TestUser user) =>
        user.SendAsync(HttpMethod.Post, "/api/v1/projects", new { user.OrganizationId, name = "Another" });

    private static Task<ApiResult> GenerateAsync(TestUser user, Guid project, string version) =>
        user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/generation-jobs", new { blueprintVersionId = version });

    private static Task<ApiResult> DeleteAsync(TestUser user, Guid project, string name) =>
        user.SendAsync(HttpMethod.Post, $"/api/v1/projects/{project}/delete", new { name });

    private static async Task<Dictionary<string, decimal>> ReadUsageAsync(TestUser user)
    {
        var result = await user.SendAsync(HttpMethod.Get, $"/api/v1/organizations/{user.OrganizationId}/usage");
        return result.Json!["items"]!.AsArray().ToDictionary(
            item => item!["key"]!.ToString(),
            item => item!["used"]!.GetValue<decimal>());
    }

    private string[] FindFiles(Guid project) =>
        [.. Directory.GetFiles(_platform.ObjectDirectory, "*", SearchOption.AllDirectories)
            .Where(path => path.Contains(project.ToString("N"), StringComparison.Ordinal))];

    private Task<int> CountJobsAsync(Guid project) => _platform.WithDatabaseAsync(database =>
        database.Jobs.CountAsync(job => job.ProjectId == project, Token));

    /// <summary>
    /// Looks in every table with a ProjectId column, so a new table that the purge forgets makes these tests fail.
    /// </summary>
    private Task<List<string>> FindTablesWithAsync(Guid project) => _platform.WithDatabaseAsync(async database =>
    {
        // These hold IDs and technical facts only, and expire on their own or explain costs.
        string[] kept = ["PlatformJobs", "OutboxMessages", "AuditEvents", "UsageRecords", "ModelExecutions"];
        var found = new List<string>();
        var tables = database.Model.GetEntityTypes()
            .Where(type => type.FindProperty("ProjectId") is not null)
            .Select(type => type.GetTableName()!)
            .Except(kept)
            .ToList();
        Assert.True(tables.Count >= 6);
        foreach (var table in tables)
        {
            // The names come from the model.
            var query = string.Join(' ', "SELECT COUNT(*) AS [Value] FROM", $"[{table}]", "WHERE ProjectId = {0}");
            var count = await database.Database.SqlQueryRaw<int>(query, project).SingleAsync(Token);
            if (count > 0)
            {
                found.Add(table);
            }
        }

        return found;
    });
}
