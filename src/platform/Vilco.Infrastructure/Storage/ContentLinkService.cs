using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Vilco.Application.Common;

namespace Vilco.Infrastructure.Storage;

/// <summary>Issues short-lived encrypted links, so storage keys and buckets are never disclosed.</summary>
public sealed class ContentLinkService(IDataProtectionProvider protection, TimeProvider clock) : IContentLinkService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("Vilco.Content.v1").ToTimeLimitedDataProtector();

    public ContentLink Create(ContentKind kind, Guid id)
    {
        var expires = clock.GetUtcNow() + Lifetime;
        var token = _protector.Protect($"{kind}:{id:N}", expires);
        return new ContentLink($"/api/v1/content/{token}", expires.UtcDateTime);
    }

    public (ContentKind Kind, Guid Id)? Read(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token).Split(':');
            return (Enum.Parse<ContentKind>(parts[0]), Guid.ParseExact(parts[1], "N"));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
