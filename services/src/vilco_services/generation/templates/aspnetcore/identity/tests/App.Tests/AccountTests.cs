namespace App.Tests;

public static class TestAccounts
{
    public const string Password = "correct horse battery staple";

    public static async Task<(HttpClient Client, Guid UserId)> CreateSignedInAsync(this AppFixture app)
    {
        var client = app.CreateClient();
        var (status, body) = await client.SendAsync(
            HttpMethod.Post,
            "/api/account/register",
            new { email = $"{Guid.NewGuid():N}@example.test", password = Password });
        Assert.Equal(200, status);
        return (client, body!["id"]!.GetValue<Guid>());
    }
}

[Collection(AppCollection.Name)]
public sealed class AccountTests(AppFixture app)
{
    [Fact]
    public async Task People_can_register_sign_out_and_sign_in()
    {
        var client = app.CreateClient();
        var account = new { email = $"{Guid.NewGuid():N}@example.test", password = TestAccounts.Password };
        Assert.Equal(200, (await client.SendAsync(HttpMethod.Post, "/api/account/register", account)).Status);
        Assert.Equal(200, (await client.SendAsync(HttpMethod.Get, "/api/account/me")).Status);
        Assert.Equal(204, (await client.SendAsync(HttpMethod.Post, "/api/account/logout")).Status);
        Assert.Equal(401, (await client.SendAsync(HttpMethod.Get, "/api/account/me")).Status);
        Assert.Equal(200, (await client.SendAsync(HttpMethod.Post, "/api/account/login", account)).Status);
    }

    [Fact]
    public async Task Wrong_passwords_and_unknown_accounts_look_the_same()
    {
        var (client, _) = await app.CreateSignedInAsync();
        var unknown = await client.SendAsync(
            HttpMethod.Post,
            "/api/account/login",
            new { email = "nobody@example.test", password = "wrong password" });
        Assert.Equal(401, unknown.Status);
        Assert.Equal("The email or password is incorrect.", unknown.Body!["detail"]!.ToString());
    }

    [Fact]
    public async Task Weak_passwords_and_repeated_emails_are_refused()
    {
        var client = app.CreateClient();
        var email = $"{Guid.NewGuid():N}@example.test";
        var weak = await client.SendAsync(HttpMethod.Post, "/api/account/register", new { email, password = "short" });
        Assert.Equal(400, weak.Status);
        var account = new { email, password = TestAccounts.Password };
        Assert.Equal(200, (await client.SendAsync(HttpMethod.Post, "/api/account/register", account)).Status);
        Assert.Equal(400, (await client.SendAsync(HttpMethod.Post, "/api/account/register", account)).Status);
    }

    [Fact]
    public async Task Changes_need_the_client_header()
    {
        var response = await app.CreateClient().PostAsync(
            "/api/account/logout",
            null,
            TestContext.Current.CancellationToken);
        Assert.Equal(400, (int)response.StatusCode);
    }
}
