using System.IO;
using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Services.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class SmtpPasswordResetStartTlsIntegrationTests
{
    private const string LoopbackHost = "127.0.0.1";
    private const string Username = "smtp-test-user";
    private const string Password = "smtp-test-password";
    private const string MessageMarker = "SCUTUM-RESET-TEST-MESSAGE";

    [Test]
    public async Task SendAsync_ServerWithoutStartTls_ShouldRejectWithoutSendingSecrets()
    {
        // Arrange
        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        int port = GetPort(listener);

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        Task<SmtpObservation> server = ObserveServerAsync(
            listener,
            advertiseStartTls: false,
            cancellation.Token);

        using MailMessage message = CreateMessage();

        SmtpPasswordResetMailTransport transport =
            CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                LoopbackHost,
                port,
                CreateCredentials(),
                cancellation.Token);

        SmtpObservation observation = await server;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetMailDeliveryOutcome.Failed));

            Assert.That(result.IsSuccessful, Is.False);
            Assert.That(observation.EhloSeen, Is.True);
            Assert.That(observation.StartTlsSeen, Is.False);

            Assert.That(
                observation.SensitiveCommandSeen,
                Is.False);

            Assert.That(
                cancellation.IsCancellationRequested,
                Is.False);
        });
    }

    [Test]
    public async Task SendAsync_ServerRejectsStartTls_ShouldRejectWithoutSendingSecrets()
    {
        // Arrange
        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        int port = GetPort(listener);

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        Task<SmtpObservation> server = ObserveServerAsync(
            listener,
            advertiseStartTls: true,
            cancellation.Token);

        using MailMessage message = CreateMessage();

        SmtpPasswordResetMailTransport transport =
            CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                LoopbackHost,
                port,
                CreateCredentials(),
                cancellation.Token);

        SmtpObservation observation = await server;

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetMailDeliveryOutcome.Failed));

            Assert.That(result.IsSuccessful, Is.False);
            Assert.That(observation.EhloSeen, Is.True);
            Assert.That(observation.StartTlsSeen, Is.True);

            Assert.That(
                observation.SensitiveCommandSeen,
                Is.False);

            Assert.That(
                cancellation.IsCancellationRequested,
                Is.False);
        });
    }

    [Test]
    public async Task SendAsync_ServerClosesConnection_ShouldReturnFailed()
    {
        // Arrange
        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        int port = GetPort(listener);

        using CancellationTokenSource cancellation =
            new(TimeSpan.FromSeconds(10));

        Task server = CloseConnectionAsync(
            listener,
            cancellation.Token);

        using MailMessage message = CreateMessage();

        SmtpPasswordResetMailTransport transport =
            CreateTransport();

        // Act
        PasswordResetMailDeliveryResult result =
            await transport.SendAsync(
                message,
                LoopbackHost,
                port,
                CreateCredentials(),
                cancellation.Token);

        await server;

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.Failed));

        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            cancellation.IsCancellationRequested,
            Is.False);
    }

    [Test]
    public async Task SendAsync_ServerNeverSendsGreeting_ShouldReturnTimedOut()
    {
        // Arrange
        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        int port = GetPort(listener);

        using CancellationTokenSource testDeadline =
            new(TimeSpan.FromSeconds(35));

        using MailMessage message = CreateMessage();

        SmtpPasswordResetMailTransport transport =
            CreateTransport();

        Task<PasswordResetMailDeliveryResult> delivery =
            transport.SendAsync(
                message,
                LoopbackHost,
                port,
                CreateCredentials(),
                testDeadline.Token);

        using TcpClient connection =
            await listener.AcceptTcpClientAsync(
                testDeadline.Token);

        // The server deliberately sends no SMTP greeting.

        // Act
        PasswordResetMailDeliveryResult result =
            await delivery.WaitAsync(testDeadline.Token);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordResetMailDeliveryOutcome.TimedOut));

        Assert.That(result.IsSuccessful, Is.False);

        Assert.That(
            testDeadline.IsCancellationRequested,
            Is.False);
    }

    [Test]
    public async Task SendAsync_CancelledDuringConnection_ShouldPropagateCancellation()
    {
        // Arrange
        using TcpListener listener =
            new(IPAddress.Loopback, 0);

        listener.Start();

        int port = GetPort(listener);

        using CancellationTokenSource cancellation = new();

        using CancellationTokenSource testDeadline =
            new(TimeSpan.FromSeconds(10));

        using MailMessage message = CreateMessage();

        SmtpPasswordResetMailTransport transport =
            CreateTransport();

        Task<PasswordResetMailDeliveryResult> delivery =
            transport.SendAsync(
                message,
                LoopbackHost,
                port,
                CreateCredentials(),
                cancellation.Token);

        using TcpClient connection =
            await listener.AcceptTcpClientAsync(
                testDeadline.Token);

        // Act
        await cancellation.CancelAsync();

        bool cancellationPropagated = false;

        try
        {
            await delivery.WaitAsync(testDeadline.Token);
        }
        catch (OperationCanceledException)
            when (cancellation.IsCancellationRequested &&
                  !testDeadline.IsCancellationRequested)
        {
            cancellationPropagated = true;
        }

        // Assert
        Assert.That(cancellationPropagated, Is.True);
        Assert.That(delivery.IsCanceled, Is.True);

        Assert.That(
            testDeadline.IsCancellationRequested,
            Is.False);
    }

    private static async Task<SmtpObservation> ObserveServerAsync(
        TcpListener listener,
        bool advertiseStartTls,
        CancellationToken cancellationToken)
    {
        using TcpClient connection =
            await listener.AcceptTcpClientAsync(
                cancellationToken);

        using NetworkStream network =
            connection.GetStream();

        using StreamReader reader = new(
            network,
            Encoding.ASCII,
            detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024,
            leaveOpen: true);

        using StreamWriter writer = new(
            network,
            Encoding.ASCII,
            bufferSize: 1024,
            leaveOpen: true)
        {
            NewLine = "\r\n",
            AutoFlush = true
        };

        bool ehloSeen = false;
        bool startTlsSeen = false;
        bool sensitiveCommandSeen = false;

        await writer.WriteLineAsync(
            "220 localhost ESMTP test server");

        while (!cancellationToken.IsCancellationRequested)
        {
            string command;

            try
            {
                command =
                    await reader.ReadLineAsync(
                        cancellationToken)
                    ?? string.Empty;
            }
            catch (IOException)
            {
                break;
            }

            if (command.Length == 0)
            {
                break;
            }

            if (command.Equals(
                    "QUIT",
                    StringComparison.OrdinalIgnoreCase))
            {
                await writer.WriteLineAsync(
                    "221 Closing connection");

                break;
            }

            if (command.StartsWith(
                    "EHLO ",
                    StringComparison.OrdinalIgnoreCase))
            {
                ehloSeen = true;

                await writer.WriteLineAsync(
                    "250-localhost");

                if (advertiseStartTls)
                {
                    await writer.WriteLineAsync(
                        "250-STARTTLS");
                }

                await writer.WriteLineAsync(
                    "250 AUTH PLAIN LOGIN");

                continue;
            }

            if (command.Equals(
                    "STARTTLS",
                    StringComparison.OrdinalIgnoreCase))
            {
                startTlsSeen = true;

                await writer.WriteLineAsync(
                    "454 TLS temporarily unavailable");

                continue;
            }

            if (IsSensitiveCommand(command))
            {
                sensitiveCommandSeen = true;

                await writer.WriteLineAsync(
                    "550 Operation rejected");

                break;
            }

            await writer.WriteLineAsync(
                "500 Unsupported command");
        }

        return new SmtpObservation(
            ehloSeen,
            startTlsSeen,
            sensitiveCommandSeen);
    }

    private static bool IsSensitiveCommand(
        string command)
    {
        return command.StartsWith(
                   "AUTH ",
                   StringComparison.OrdinalIgnoreCase)
               || command.StartsWith(
                   "MAIL FROM:",
                   StringComparison.OrdinalIgnoreCase)
               || command.StartsWith(
                   "RCPT TO:",
                   StringComparison.OrdinalIgnoreCase)
               || command.Equals(
                   "DATA",
                   StringComparison.OrdinalIgnoreCase)
               || command.StartsWith(
                   "BDAT ",
                   StringComparison.OrdinalIgnoreCase)
               || command.Contains(
                   Username,
                   StringComparison.Ordinal)
               || command.Contains(
                   Password,
                   StringComparison.Ordinal)
               || command.Contains(
                   MessageMarker,
                   StringComparison.Ordinal);
    }

    private static async Task CloseConnectionAsync(
        TcpListener listener,
        CancellationToken cancellationToken)
    {
        using TcpClient connection =
            await listener.AcceptTcpClientAsync(
                cancellationToken);
    }

    private static int GetPort(TcpListener listener) =>
        ((IPEndPoint)listener.LocalEndpoint).Port;

    private static SmtpPasswordResetMailTransport CreateTransport() =>
        new(
            NullLogger<SmtpPasswordResetMailTransport>.Instance);

    private static NetworkCredential CreateCredentials() =>
        new(Username, Password);

    private static MailMessage CreateMessage() =>
        new(
            "no-reply@example.test",
            "recipient@example.test")
        {
            Subject = "SCUTUM password reset test",
            Body = MessageMarker,
            IsBodyHtml = false
        };

    private readonly record struct SmtpObservation(
        bool EhloSeen,
        bool StartTlsSeen,
        bool SensitiveCommandSeen);
}
