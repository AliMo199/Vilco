using System.Net;
using System.Threading.Channels;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Vilco.Infrastructure.Identity;

public interface IAccountEmailSender
{
    Task SendConfirmationAsync(string address, Guid userId, string token, CancellationToken cancellationToken);

    Task SendPasswordResetAsync(string address, Guid userId, string token, CancellationToken cancellationToken);
}

public sealed record AccountEmail(string Address, string Subject, string Page, string Introduction, Guid UserId, string Link)
{
    public string Text => $"{Introduction}\n\n{Link}\n\nIf you did not ask for this, you can ignore this message.\n";

    public static AccountEmail Confirmation(string publicUrl, string address, Guid userId, string token) => new(
        address,
        "Confirm your Vilco email address",
        "confirm-email",
        "Open this link to confirm your email address:",
        userId,
        CreateLink(publicUrl, "confirm-email", userId, token));

    public static AccountEmail PasswordReset(string publicUrl, string address, Guid userId, string token) => new(
        address,
        "Reset your Vilco password",
        "reset-password",
        "Open this link to choose a new password:",
        userId,
        CreateLink(publicUrl, "reset-password", userId, token));

    // The token sits in the fragment, which browsers do not send to servers or referrers.
    private static string CreateLink(string publicUrl, string page, Guid userId, string token) =>
        $"{publicUrl.TrimEnd('/')}/{page}#user={userId}&token={WebUtility.UrlEncode(token)}";
}

/// <summary>
/// Development only: writes messages to a local folder. Links are credentials, so they are never logged.
/// </summary>
public sealed class PickupDirectoryEmailSender(string directory, string publicUrl, TimeProvider clock)
    : IAccountEmailSender
{
    public Task SendConfirmationAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        WriteAsync(AccountEmail.Confirmation(publicUrl, address, userId, token), cancellationToken);

    public Task SendPasswordResetAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        WriteAsync(AccountEmail.PasswordReset(publicUrl, address, userId, token), cancellationToken);

    private async Task WriteAsync(AccountEmail email, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var fileName = $"{clock.GetUtcNow():yyyyMMddHHmmssfff}-{email.Page}-{email.UserId:N}.txt";
        await File.WriteAllTextAsync(
            Path.Combine(directory, fileName),
            $"To: {email.Address}\nSubject: {email.Subject}\n\n{email.Link}\n",
            cancellationToken);
    }
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>The sender, for example: Vilco &lt;no-reply@example.com&gt;</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>Only for a mail server on the same computer during development.</summary>
    public bool AllowUnencrypted { get; set; }
}

/// <summary>
/// Sends through any SMTP provider. Messages wait in memory, so an answer never takes longer because an account exists,
/// and a mail server that is down does not break a request. A restart loses waiting messages, but people can ask again.
/// </summary>
public sealed partial class SmtpEmailSender(SmtpOptions options, string publicUrl, ILogger<SmtpEmailSender> logger)
    : BackgroundService, IAccountEmailSender
{
    private const int Attempts = 3;

    private readonly Channel<AccountEmail> _queue = Channel.CreateBounded<AccountEmail>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite });

    public Task SendConfirmationAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        Enqueue(AccountEmail.Confirmation(publicUrl, address, userId, token));

    public Task SendPasswordResetAsync(string address, Guid userId, string token, CancellationToken cancellationToken) =>
        Enqueue(AccountEmail.PasswordReset(publicUrl, address, userId, token));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var email in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            for (var attempt = 1; attempt <= Attempts; attempt++)
            {
                try
                {
                    await SendAsync(email, stoppingToken);
                    break;
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogFailed(exception, email.Page, email.UserId, attempt);
                    await Task.Delay(TimeSpan.FromSeconds(attempt * 2), stoppingToken);
                }
            }
        }
    }

    private Task Enqueue(AccountEmail email)
    {
        _queue.Writer.TryWrite(email);
        return Task.CompletedTask;
    }

    private async Task SendAsync(AccountEmail email, CancellationToken cancellationToken)
    {
        using var message = new MimeMessage
        {
            Subject = email.Subject,
            Body = new TextPart("plain") { Text = email.Text },
        };
        message.From.Add(MailboxAddress.Parse(options.From));
        message.To.Add(new MailboxAddress(string.Empty, email.Address));

        using var client = new SmtpClient { Timeout = 20_000 };
        var security = options.AllowUnencrypted
            ? SecureSocketOptions.None
            : options.Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(options.Host, options.Port, security, cancellationToken);
        if (options.UserName.Length > 0)
        {
            await client.AuthenticateAsync(options.UserName, options.Password, cancellationToken);
        }

        await client.SendAsync(new SendRequest(message), cancellationToken);
        await client.DisconnectAsync(quit: true, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending {Page} to user {UserId} failed, attempt {Attempt}")]
    private partial void LogFailed(Exception exception, string page, Guid userId, int attempt);
}
