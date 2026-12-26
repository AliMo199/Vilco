using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Vilco.Application.Common;
using Vilco.Application.Projects;
using Vilco.Domain.Operations;
using Vilco.Domain.Organizations;
using Vilco.Infrastructure.Persistence;

namespace Vilco.Infrastructure.Identity;

public sealed class ApplicationUser : IdentityUser<Guid>
{
    public const int DisplayNameMaxLength = 100;

    public string DisplayName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}

public sealed class UserDirectory(VilcoDbContext database, ILookupNormalizer normalizer) : IUserDirectory
{
    public Task<DirectoryUser?> FindConfirmedByEmailAsync(string email, CancellationToken cancellationToken)
    {
        var normalized = normalizer.NormalizeEmail(email);
        return database.Users.AsNoTracking()
            .Where(user => user.NormalizedEmail == normalized && user.EmailConfirmed)
            .Select(user => new DirectoryUser(user.Id, user.Email!, user.DisplayName))
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, DirectoryUser>> GetAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken) =>
        await database.Users.AsNoTracking()
            .Where(user => userIds.Contains(user.Id))
            .Select(user => new DirectoryUser(user.Id, user.Email!, user.DisplayName))
            .ToDictionaryAsync(user => user.Id, cancellationToken);
}

public sealed record RegisterRequest(string? Email, string? Password, string? DisplayName, string? OrganizationName);

public sealed record LoginRequest(string? Email, string? Password);

public sealed record EmailRequest(string? Email);

public sealed record ConfirmEmailRequest(Guid UserId, string? Token);

public sealed record ResetPasswordRequest(Guid UserId, string? Token, string? NewPassword);

public sealed record DeleteAccountRequest(string? Password);

public sealed record AccountDto(Guid Id, string Email, string DisplayName, bool EmailConfirmed);

public sealed class AccountService(
    UserManager<ApplicationUser> users,
    SignInManager<ApplicationUser> signIn,
    VilcoDbContext database,
    DeletionService deletion,
    IAccountEmailSender email,
    IRequestContext request,
    TimeProvider clock)
{
    // Identity hashes the whole password, so an unbounded one would be a cheap CPU attack.
    private const int PasswordMaxLength = 128;

    private DateTime NowUtc => clock.GetUtcNow().UtcDateTime;

    public async Task<AccountDto> RegisterAsync(RegisterRequest input, CancellationToken cancellationToken)
    {
        var address = Validate.RequiredText(input.Email, "email", 254);
        var password = CheckPasswordLength(input.Password, "password");
        var displayName = Validate.RequiredText(input.DisplayName, "displayName", ApplicationUser.DisplayNameMaxLength);
        var organizationName = Validate.OptionalText(
            input.OrganizationName,
            "organizationName",
            Organization.NameMaxLength);
        var user = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = address,
            Email = address,
            DisplayName = displayName,
            CreatedAtUtc = NowUtc,
        };

        // The account and its first organization are created together or not at all.
        var strategy = database.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            database.ChangeTracker.Clear();
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            ThrowIfFailed(await users.CreateAsync(user, password));
            var organization = Organization.Create(
                organizationName.Length > 0 ? organizationName : "My workspace",
                user.Id,
                NowUtc);
            database.Organizations.Add(organization);
            Audit("account.registered", user.Id);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        await SendConfirmationAsync(user, cancellationToken);
        await signIn.SignInAsync(user, isPersistent: false);
        return ToDto(user);
    }

    public async Task<AccountDto> LoginAsync(LoginRequest input, CancellationToken cancellationToken)
    {
        var address = Validate.RequiredText(input.Email, "email", 254);
        var password = CheckPasswordLength(input.Password, "password");
        var user = await users.FindByEmailAsync(address);
        if (user is null)
        {
            // Hash anyway, so response time does not reveal whether the account exists.
            users.PasswordHasher.HashPassword(new ApplicationUser(), password);
            throw new InvalidCredentialsException();
        }

        var result = await signIn.PasswordSignInAsync(user, password, isPersistent: false, lockoutOnFailure: true);
        Audit(result.Succeeded ? "account.login_succeeded" : "account.login_failed", user.Id);
        await database.SaveChangesAsync(cancellationToken);
        return result.Succeeded ? ToDto(user) : throw new InvalidCredentialsException();
    }

    public async Task LogoutAsync(CancellationToken cancellationToken)
    {
        Audit("account.logout", request.UserId);
        await database.SaveChangesAsync(cancellationToken);
        await signIn.SignOutAsync();
    }

    public async Task<AccountDto?> GetCurrentAsync(CancellationToken cancellationToken) =>
        await database.Users.AsNoTracking()
            .Where(user => user.Id == request.UserId)
            .Select(user => new AccountDto(user.Id, user.Email!, user.DisplayName, user.EmailConfirmed))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task ResendConfirmationAsync(CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(request.UserId.ToString());
        if (user is { EmailConfirmed: false })
        {
            await SendConfirmationAsync(user, cancellationToken);
        }
    }

    public async Task ConfirmEmailAsync(ConfirmEmailRequest input, CancellationToken cancellationToken)
    {
        var user = await users.FindByIdAsync(input.UserId.ToString());
        if (user is null || !(await users.ConfirmEmailAsync(user, input.Token ?? string.Empty)).Succeeded)
        {
            throw InvalidLink();
        }

        Audit("account.email_confirmed", user.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Always completes the same way, so callers cannot discover accounts.</summary>
    public async Task RequestPasswordResetAsync(EmailRequest input, CancellationToken cancellationToken)
    {
        var address = Validate.RequiredText(input.Email, "email", 254);
        if (await users.FindByEmailAsync(address) is not { } user)
        {
            return;
        }

        var token = await users.GeneratePasswordResetTokenAsync(user);
        await email.SendPasswordResetAsync(user.Email!, user.Id, token, cancellationToken);
        Audit("account.password_reset_requested", user.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    public async Task ResetPasswordAsync(ResetPasswordRequest input, CancellationToken cancellationToken)
    {
        var password = CheckPasswordLength(input.NewPassword, "newPassword");
        var user = await users.FindByIdAsync(input.UserId.ToString()) ?? throw InvalidLink();
        var result = await users.ResetPasswordAsync(user, input.Token ?? string.Empty, password);
        if (result.Errors.Any(error => error.Code == nameof(IdentityErrorDescriber.InvalidToken)))
        {
            throw InvalidLink();
        }

        ThrowIfFailed(result, "newPassword");
        await users.SetLockoutEndDateAsync(user, null);
        Audit("account.password_reset", user.Id);
        await database.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Ends the account. Organizations where nobody else is left go with it. The row stays without personal data,
    /// because projects and the audit history of others refer to it.
    /// </summary>
    public async Task DeleteAsync(DeleteAccountRequest input, CancellationToken cancellationToken)
    {
        var password = CheckPasswordLength(input.Password, "password");
        var user = await users.FindByIdAsync(request.UserId.ToString()) ?? throw new InvalidCredentialsException();
        if (!(await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)).Succeeded)
        {
            throw new RequestInvalidException("password", "The password is incorrect.");
        }

        await deletion.LeaveAllAsync(user.Id, cancellationToken);
        user.UserName = $"deleted-{user.Id:N}";
        user.NormalizedUserName = user.UserName.ToUpperInvariant();
        user.Email = null;
        user.NormalizedEmail = null;
        user.EmailConfirmed = false;
        user.DisplayName = "Deleted user";
        user.PasswordHash = null;

        // Ends the sessions on other devices.
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
        Audit("account.deleted", user.Id);
        await database.SaveChangesAsync(cancellationToken);
        await signIn.SignOutAsync();
    }

    private static AccountDto ToDto(ApplicationUser user) =>
        new(user.Id, user.Email!, user.DisplayName, user.EmailConfirmed);

    private static RequestInvalidException InvalidLink() =>
        new("token", "This link is invalid or has expired.", "invalid_link");

    private static string CheckPasswordLength(string? password, string field) => password switch
    {
        null or "" => throw new RequestInvalidException(field, "This field is required."),
        { Length: > PasswordMaxLength } =>
            throw new RequestInvalidException(field, $"Use at most {PasswordMaxLength} characters."),
        _ => password,
    };

    private static void ThrowIfFailed(IdentityResult result, string passwordField = "password")
    {
        if (result.Errors.FirstOrDefault() is not { } error)
        {
            return;
        }

        var isPassword = error.Code.StartsWith("Password", StringComparison.Ordinal);
        throw new RequestInvalidException(isPassword ? passwordField : "email", error.Description);
    }

    private async Task SendConfirmationAsync(ApplicationUser user, CancellationToken cancellationToken)
    {
        var token = await users.GenerateEmailConfirmationTokenAsync(user);
        await email.SendConfirmationAsync(user.Email!, user.Id, token, cancellationToken);
    }

    private void Audit(string action, Guid userId) => database.AuditEvents.Add(new AuditEvent
    {
        Action = action,
        ResourceType = "user",
        ResourceId = userId,
        ActorUserId = userId,
        CorrelationId = request.CorrelationId,
        OccurredAtUtc = NowUtc,
    });
}

public sealed class InvalidCredentialsException()
    : ApplicationFailureException("invalid_credentials", "The email or password is incorrect.");
