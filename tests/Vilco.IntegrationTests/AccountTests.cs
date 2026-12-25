using Vilco.Infrastructure.Identity;

namespace Vilco.IntegrationTests;

[Collection(PlatformCollection.Name)]
public sealed class AccountTests(PlatformFixture platform)
{
    [Theory]
    [InlineData("GET", "/api/v1/auth/me")]
    [InlineData("GET", "/api/v1/organizations")]
    [InlineData("GET", "/api/v1/projects")]
    [InlineData("POST", "/api/v1/projects")]
    [InlineData("GET", "/api/v1/jobs/7f3f8a52-6f0a-4a35-9d52-0f5c0a2f4e11")]
    public async Task Private_endpoints_reject_anonymous_callers(string method, string url)
    {
        var result = await platform.CreateAnonymous().SendAsync(new HttpMethod(method), url);
        Assert.Equal(401, result.Status);
    }

    [Fact]
    public async Task Changes_without_the_client_header_are_rejected()
    {
        var user = await platform.RegisterAsync();
        var result = await user.SendAsync(
            HttpMethod.Post,
            "/api/v1/projects",
            new { user.OrganizationId, name = "Forged" },
            withClientHeader: false);
        Assert.Equal((400, "client_header_missing"), (result.Status, result.Code));
    }

    [Fact]
    public async Task Session_cookie_is_protected_and_logout_ends_it()
    {
        var user = await platform.RegisterAsync();
        var login = await user.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { user.Email, PlatformFixture.Password });
        var cookie = Assert.Single(login.Response.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(204, (await user.SendAsync(HttpMethod.Post, "/api/v1/auth/logout")).Status);
        Assert.Equal(401, (await user.SendAsync(HttpMethod.Get, "/api/v1/auth/me")).Status);
    }

    [Fact]
    public async Task Login_failures_look_the_same_and_lock_the_account()
    {
        var user = await platform.RegisterAsync();
        var visitor = platform.CreateAnonymous();
        var unknown = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { email = "nobody@example.test", password = "wrong password here" });

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var wrong = await visitor.SendAsync(
                HttpMethod.Post,
                "/api/v1/auth/login",
                new { user.Email, password = "wrong password here" });
            Assert.Equal(401, wrong.Status);
            Assert.Equal(unknown.Json!["detail"]!.ToString(), wrong.Json!["detail"]!.ToString());
        }

        var locked = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { user.Email, PlatformFixture.Password });
        Assert.Equal(401, locked.Status);
    }

    [Fact]
    public async Task Weak_password_is_rejected_without_creating_an_account()
    {
        var visitor = platform.CreateAnonymous();
        var email = $"{Guid.NewGuid():N}@example.test";
        var result = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/register",
            new { email, password = "short", displayName = "Weak" });
        Assert.Equal(400, result.Status);
        Assert.NotNull(result.Json!["errors"]!["password"]);
        Assert.False(await platform.WithDatabaseAsync(database =>
            Task.FromResult(database.Users.Any(user => user.Email == email))));
    }

    [Fact]
    public async Task Password_reset_works_once_and_hides_unknown_accounts()
    {
        var user = await platform.RegisterAsync();
        var visitor = platform.CreateAnonymous();
        var unknown = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/forgot-password",
            new { email = "nobody@example.test" });
        var known = await visitor.SendAsync(HttpMethod.Post, "/api/v1/auth/forgot-password", new { user.Email });
        Assert.Equal((202, 202), (unknown.Status, known.Status));

        var (userId, token) = platform.ReadLink(user.Id, "reset-password");
        var reset = new { userId, token, newPassword = "another long passphrase" };
        Assert.Equal(204, (await visitor.SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password", reset)).Status);

        var replay = await visitor.SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password", reset);
        Assert.Equal((400, "invalid_link"), (replay.Status, replay.Code));
        var oldPassword = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { user.Email, PlatformFixture.Password });
        Assert.Equal(401, oldPassword.Status);
        var newPassword = await visitor.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/login",
            new { user.Email, password = "another long passphrase" });
        Assert.Equal(200, newPassword.Status);
    }

    [Fact]
    public async Task Email_tokens_cannot_be_used_for_another_user()
    {
        var first = await platform.RegisterAsync();
        var second = await platform.RegisterAsync();
        var (_, token) = platform.ReadLink(first.Id, "confirm-email");
        var result = await second.SendAsync(
            HttpMethod.Post,
            "/api/v1/auth/confirm-email",
            new ConfirmEmailRequest(second.Id, token));
        Assert.Equal(400, result.Status);
    }
}
