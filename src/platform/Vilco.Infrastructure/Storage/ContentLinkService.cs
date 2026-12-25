using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Vilco.Application.Common;

namespace Vilco.Infrastructure.Storage;

/// <summary>Issues short-lived encrypted links, so storage keys and buckets are never disclosed.</summary>
public sealed class ContentLinkService(IDataProtectionProvider protection, TimeProvider clock) : IContentLinkService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("Vilco.AssetVariant.v1").ToTimeLimitedDataProtector();

    public ContentLink CreateVariantLink(Guid variantId)
    {
        var expires = clock.GetUtcNow() + Lifetime;
        var token = _protector.Protect(variantId.ToString("N"), expires);
        return new ContentLink($"/api/v1/content/{token}", expires.UtcDateTime);
    }

    public Guid? ReadVariantId(string token)
    {
        try
        {
            return Guid.TryParseExact(_protector.Unprotect(token), "N", out var variantId) ? variantId : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
