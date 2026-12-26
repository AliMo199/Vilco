using Microsoft.AspNetCore.Identity;

namespace App.Infrastructure.Accounts;

public sealed class AppUser : IdentityUser<Guid>
{
    public const int DisplayNameMaxLength = 100;

    public string? DisplayName { get; set; }
}
