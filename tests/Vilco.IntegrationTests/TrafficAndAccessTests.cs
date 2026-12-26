using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed partial class TrafficAndAccessTests(PlatformFixture platform)
{
    private static readonly string[] Public =
    [
        "/api/v1/auth/register", "/api/v1/auth/login", "/api/v1/auth/confirm-email", "/api/v1/auth/forgot-password",
        "/api/v1/auth/reset-password", "/api/v1/content/{token}", "/health/live", "/health/ready", "/openapi/{documentName}.json",
    ];

    [Fact]
    public async Task Every_endpoint_needs_a_session_and_hides_other_tenants()
    {
        var outsider = await platform.RegisterAsync();
        var endpoints = platform.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Select(endpoint => (
                Path: "/" + endpoint.RoutePattern.RawText!.Trim('/'),
                Methods: endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"],
                IsPublic: endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null))
            .ToList();
        Assert.True(endpoints.Count > 45);
        Assert.Equal(Public.Order(), endpoints.Where(endpoint => endpoint.IsPublic).Select(endpoint => endpoint.Path).Distinct().Order());

        foreach (var (path, methods, _) in endpoints.Where(endpoint => !endpoint.IsPublic))
        {
            var url = Parameter().Replace(path, Guid.NewGuid().ToString());
            foreach (var method in methods)
            {
                var anonymous = await platform.CreateAnonymous().SendAsync(new HttpMethod(method), url, new { });
                Assert.True(anonymous.Status == 401, $"{method} {path} answered {anonymous.Status} without a session");
                if (url != path)
                {
                    // Input can be checked first, but nothing may succeed or say that the thing belongs to someone else.
                    var other = await outsider.SendAsync(new HttpMethod(method), url, method == "GET" ? null : new { });
                    Assert.True(other.Status is 400 or 404 or 415, $"{method} {path} answered {other.Status} for an unknown ID");
                }
            }
        }
    }

    [Fact]
    public async Task Starting_expensive_work_is_limited_for_each_person()
    {
        await using var factory = Limited(new() { ["RateLimits:StartsPerMinute"] = "3" });
        var (first, second) = (await SignInAsync(factory), await SignInAsync(factory));
        var url = $"/api/v1/projects/{Guid.NewGuid()}/generation-jobs";
        var body = new { blueprintVersionId = Guid.NewGuid() };
        for (var attempt = 0; attempt < 3; attempt++)
        {
            Assert.Equal(404, (await first.SendAsync(HttpMethod.Post, url, body)).Status);
        }

        var rejected = await first.SendAsync(HttpMethod.Post, url, body);
        Assert.Equal((429, "too_many_requests"), (rejected.Status, rejected.Code));
        Assert.InRange(rejected.Response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        Assert.Equal(200, (await first.SendAsync(HttpMethod.Get, "/api/v1/projects")).Status);
        Assert.Equal(404, (await second.SendAsync(HttpMethod.Post, url, body)).Status);
    }

    [Fact]
    public async Task General_limit_covers_every_request_except_health_checks()
    {
        await using var factory = Limited(new() { ["RateLimits:RequestsPerMinute"] = "5" });
        var visitor = new TestUser(factory.CreateClient());
        var statuses = new List<int>();
        for (var attempt = 0; attempt < 7; attempt++)
        {
            statuses.Add((await visitor.SendAsync(HttpMethod.Get, "/api/v1/content/none")).Status);
        }

        Assert.Equal([404, 404, 404, 404, 404, 429, 429], statuses);
        Assert.Equal(200, (await visitor.SendAsync(HttpMethod.Get, "/health/live")).Status);
    }

    [Theory]
    [InlineData("", "10.0.0.5", 429)]
    [InlineData("10.0.0.0/24", "10.0.0.5", 401)]
    [InlineData("10.0.0.0/24", "203.0.113.9", 429)]
    public async Task Only_trusted_proxies_can_name_the_visitor(string trusted, string caller, int expected)
    {
        await using var factory = Limited(new()
        {
            ["RateLimits:AuthPerMinute"] = "2",
            ["Proxy:TrustedNetworks:0"] = trusted.Length > 0 ? trusted : null,
            ["Test:Address"] = caller,
        });
        using var client = factory.CreateClient();
        var status = 0;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            {
                Content = new StringContent(
                    """{"email":"nobody@example.test","password":"wrong password"}""",
                    System.Text.Encoding.UTF8,
                    "application/json"),
            };
            request.Headers.Add("X-Vilco-Client", "tests");
            request.Headers.Add("X-Forwarded-For", $"198.51.100.{attempt}");
            status = (int)(await client.SendAsync(request, TestContext.Current.CancellationToken)).StatusCode;
        }

        Assert.Equal(expected, status);
    }

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    private WebApplicationFactory<Program> Limited(Dictionary<string, string?> settings) =>
        platform.WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings.Where(setting => setting.Value is not null))
            {
                builder.UseSetting(key, value);
            }

            if (settings.TryGetValue("Test:Address", out var address))
            {
                builder.ConfigureTestServices(services =>
                    services.AddSingleton<IStartupFilter>(new CallerAddress(IPAddress.Parse(address!))));
            }
        });

    private async Task<TestUser> SignInAsync(WebApplicationFactory<Program> factory)
    {
        var account = await platform.RegisterAsync();
        var user = new TestUser(factory.CreateClient());
        var login = await user.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { account.Email, PlatformFixture.Password });
        Assert.Equal(200, login.Status);
        return user;
    }

    private sealed class CallerAddress(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = address;
                return following(context);
            });
            next(app);
        };
    }
}
