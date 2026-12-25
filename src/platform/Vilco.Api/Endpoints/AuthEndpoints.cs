using Microsoft.AspNetCore.Http.HttpResults;
using Vilco.Infrastructure.Identity;

namespace Vilco.Api.Endpoints;

public static class AuthEndpoints
{
    public const string RateLimitPolicy = "auth";

    public static void MapAuth(this IEndpointRouteBuilder api)
    {
        var anonymous = api.MapGroup("/auth").WithTags("Auth").AllowAnonymous().RequireRateLimiting(RateLimitPolicy);
        anonymous.MapPost("/register", async (RegisterRequest input, AccountService accounts, CancellationToken token) =>
            TypedResults.Ok(await accounts.RegisterAsync(input, token))).WithName("Register");
        anonymous.MapPost("/login", async (LoginRequest input, AccountService accounts, CancellationToken token) =>
            TypedResults.Ok(await accounts.LoginAsync(input, token))).WithName("Login");
        anonymous.MapPost("/confirm-email", async (ConfirmEmailRequest input, AccountService accounts, CancellationToken token) =>
        {
            await accounts.ConfirmEmailAsync(input, token);
            return TypedResults.NoContent();
        }).WithName("ConfirmEmail");
        anonymous.MapPost("/forgot-password", async (EmailRequest input, AccountService accounts, CancellationToken token) =>
        {
            await accounts.RequestPasswordResetAsync(input, token);
            return TypedResults.Accepted((string?)null);
        }).WithName("ForgotPassword");
        anonymous.MapPost("/reset-password", async (ResetPasswordRequest input, AccountService accounts, CancellationToken token) =>
        {
            await accounts.ResetPasswordAsync(input, token);
            return TypedResults.NoContent();
        }).WithName("ResetPassword");

        var account = api.MapGroup("/auth").WithTags("Auth").RequireAuthorization();
        account.MapGet("/me", GetCurrentAsync).WithName("GetCurrentAccount");
        account.MapPost("/logout", async (AccountService accounts, CancellationToken token) =>
        {
            await accounts.LogoutAsync(token);
            return TypedResults.NoContent();
        }).WithName("Logout");
        account.MapPost("/resend-confirmation", async (AccountService accounts, CancellationToken token) =>
        {
            await accounts.ResendConfirmationAsync(token);
            return TypedResults.Accepted((string?)null);
        }).RequireRateLimiting(RateLimitPolicy).WithName("ResendConfirmation");
    }

    private static async Task<Results<Ok<AccountDto>, UnauthorizedHttpResult>> GetCurrentAsync(
        AccountService accounts,
        CancellationToken token) =>
        await accounts.GetCurrentAsync(token) is { } account
            ? TypedResults.Ok(account)
            : TypedResults.Unauthorized();
}
