using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Vilco.Application.Ai;

namespace Vilco.Infrastructure.Identity;

public sealed class SecretProtector(IDataProtectionProvider protection) : ISecretProtector
{
    public string Protect(Guid organizationId, string secret) => For(organizationId).Protect(secret);

    public string? Unprotect(Guid organizationId, string protectedSecret)
    {
        try
        {
            return For(organizationId).Unprotect(protectedSecret);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private IDataProtector For(Guid organizationId) =>
        protection.CreateProtector("Vilco.AiConnection.v1", organizationId.ToString("N"));
}
