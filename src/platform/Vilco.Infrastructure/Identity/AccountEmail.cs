using System.Net;

namespace Vilco.Infrastructure.Identity;

public interface IAccountEmailSender
{
    Task SendConfirmationAsync(string address, Guid userId, string token, CancellationToken cancellationToken);

    Task SendPasswordResetAsync(string address, Guid userId, string token, CancellationToken cancellationToken);
}

/// <summary>
/// Development only: writes messages to a local folder. Links are credentials, so they are never logged.
/// </summary>
public sealed class PickupDirectoryEmailSender(string directory, string publicUrl, TimeProvider clock)
    : IAccountEmailSender
{
    public Task SendConfirmationAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        WriteAsync(address, "Confirm your Vilco email address", "confirm-email", userId, token, cancellationToken);

    public Task SendPasswordResetAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        WriteAsync(address, "Reset your Vilco password", "reset-password", userId, token, cancellationToken);

    private async Task WriteAsync(
        string address,
        string subject,
        string page,
        Guid userId,
        string token,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);

        // The token sits in the fragment, which browsers do not send to servers or referrers.
        var link = $"{publicUrl.TrimEnd('/')}/{page}#user={userId}&token={WebUtility.UrlEncode(token)}";
        var fileName = $"{clock.GetUtcNow():yyyyMMddHHmmssfff}-{page}-{userId:N}.txt";
        await File.WriteAllTextAsync(
            Path.Combine(directory, fileName),
            $"To: {address}\nSubject: {subject}\n\n{link}\n",
            cancellationToken);
    }
}
