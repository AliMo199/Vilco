using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Vilco.Application.Common;

namespace Vilco.Infrastructure.Storage;

/// <summary>Issues short-lived encrypted links, so storage keys and buckets are never disclosed.</summary>
public sealed class ContentLinkService(IDataProtectionProvider protection, TimeProvider clock) : IContentLinkService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ITimeLimitedDataProtector _protector =
        protection.CreateProtector("Vilco.AssetContent.v1").ToTimeLimitedDataProtector();

    public ContentLink CreateAssetLink(Guid assetId)
    {
        var expires = clock.GetUtcNow() + Lifetime;
        var token = _protector.Protect(assetId.ToString("N"), expires);
        return new ContentLink($"/api/v1/content/{token}", expires.UtcDateTime);
    }

    public Guid? ReadAssetId(string token)
    {
        try
        {
            return Guid.TryParseExact(_protector.Unprotect(token), "N", out var assetId) ? assetId : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
