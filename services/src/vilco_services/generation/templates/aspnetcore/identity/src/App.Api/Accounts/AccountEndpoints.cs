using System.Security.Claims;
using App.Application.Common;
using App.Infrastructure.Accounts;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;

namespace App.Api.Accounts;

public sealed record RegisterInput(string? Email, string? Password, string? DisplayName);

public sealed record SignInInput(string? Email, string? Password);

public sealed record AccountDto(Guid Id, string Email, string? DisplayName);

public static class AccountEndpoints
{
    public const string RateLimitPolicy = "account";

    private const int MaxPasswordLength = 128;

    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/account").WithTags("Account");
        group.MapPost("/register", RegisterAsync).AllowAnonymous().RequireRateLimiting(RateLimitPolicy).WithName("Register");
        group.MapPost("/login", SignInAsync).AllowAnonymous().RequireRateLimiting(RateLimitPolicy).WithName("SignIn");
        group.MapPost("/logout", async (SignInManager<AppUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return TypedResults.NoContent();
        }).WithName("SignOut");
        group.MapGet("/me", async Task<Results<Ok<AccountDto>, UnauthorizedHttpResult>> (
            ClaimsPrincipal principal,
            UserManager<AppUser> users) =>
            await users.GetUserAsync(principal) is { } user ? TypedResults.Ok(ToDto(user)) : TypedResults.Unauthorized())
            .WithName("GetAccount");
    }

    private static async Task<Ok<AccountDto>> RegisterAsync(
        RegisterInput input,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn)
    {
        var checker = new InputChecker();
        var email = checker.Email(input.Email, "email", required: true);
        var password = checker.Text(input.Password, "password", required: true, MaxPasswordLength);
        var displayName = checker.Text(input.DisplayName, "displayName", required: false, AppUser.DisplayNameMaxLength);
        checker.ThrowIfInvalid();

        var user = new AppUser { Id = Guid.CreateVersion7(), UserName = email, Email = email, DisplayName = displayName };
        var result = await users.CreateAsync(user, input.Password!);
        if (!result.Succeeded)
        {
            var error = result.Errors.First();
            var field = error.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email";
            throw new InvalidInputException(new Dictionary<string, string[]> { [field] = [error.Description] });
        }

        await signIn.SignInAsync(user, isPersistent: false);
        return TypedResults.Ok(ToDto(user));
    }

    private static async Task<Results<Ok<AccountDto>, ProblemHttpResult>> SignInAsync(
        SignInInput input,
        UserManager<AppUser> users,
        SignInManager<AppUser> signIn)
    {
        var password = input.Password ?? string.Empty;
        var user = await users.FindByEmailAsync(input.Email?.Trim() ?? string.Empty);
        if (user is not null && password.Length <= MaxPasswordLength)
        {
            var result = await signIn.PasswordSignInAsync(user, password, isPersistent: false, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                return TypedResults.Ok(ToDto(user));
            }
        }
        else if (password.Length <= MaxPasswordLength)
        {
            // Hash anyway, so that response time does not reveal whether the account exists.
            users.PasswordHasher.HashPassword(new AppUser(), password);
        }

        return TypedResults.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            detail: "The email or password is incorrect.");
    }

    private static AccountDto ToDto(AppUser user) => new(user.Id, user.Email!, user.DisplayName);
}
