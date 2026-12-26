using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Vilco.Infrastructure.Identity;

namespace Vilco.IntegrationTests;

public sealed class SmtpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Messages_arrive_and_a_failed_attempt_is_repeated()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var sender = Create(server, allowUnencrypted: true);
        await sender.StartAsync(Token);
        await sender.SendConfirmationAsync("ada@example.test", Guid.Empty, "a+b/c=", Token);

        // The first connection breaks before the greeting.
        (await server.AcceptTcpClientAsync(Token)).Dispose();
        var message = await ReceiveAsync(server);
        Assert.Contains("To: ada@example.test", message, StringComparison.Ordinal);
        Assert.Contains("From: Vilco <no-reply@example.test>", message, StringComparison.Ordinal);
        Assert.Contains("https://vilco.test/confirm-email#user=", message.Replace("=3D", "=", StringComparison.Ordinal), StringComparison.Ordinal);
        await sender.StopAsync(Token);
    }

    [Fact]
    public async Task Nothing_is_sent_when_the_server_does_not_offer_encryption()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        using var sender = Create(server, allowUnencrypted: false);
        await sender.StartAsync(Token);
        await sender.SendPasswordResetAsync("ada@example.test", Guid.Empty, "secret-token", Token);
        Assert.DoesNotContain("reset-password", await ReceiveAsync(server), StringComparison.Ordinal);
        await sender.StopAsync(Token);
    }

    private static SmtpEmailSender Create(TcpListener server, bool allowUnencrypted) => new(
        new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = ((IPEndPoint)server.LocalEndpoint).Port,
            From = "Vilco <no-reply@example.test>",
            AllowUnencrypted = allowUnencrypted,
        },
        "https://vilco.test/",
        NullLogger<SmtpEmailSender>.Instance);

    /// <summary>Speaks just enough SMTP for one message and returns everything the client sent.</summary>
    private static async Task<string> ReceiveAsync(TcpListener server)
    {
        using var client = await server.AcceptTcpClientAsync(Token);
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
        var received = new StringBuilder();
        var isMessage = false;
        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync(Token) is { } line)
        {
            received.AppendLine(line);
            if (isMessage)
            {
                if (line != ".")
                {
                    continue;
                }

                isMessage = false;
            }

            var isData = line.StartsWith("DATA", StringComparison.OrdinalIgnoreCase);
            var isQuit = line.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase);
            await writer.WriteLineAsync(isData ? "354 go" : isQuit ? "221 bye" : "250 ok");
            isMessage = isData;
            if (isQuit)
            {
                break;
            }
        }

        return received.ToString();
    }
}
