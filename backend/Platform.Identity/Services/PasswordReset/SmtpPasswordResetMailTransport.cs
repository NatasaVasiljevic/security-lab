using System.Net;
using System.Net.Mail;
using System.Net.Sockets;
using System.Security.Authentication;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using SmtpClient = MailKit.Net.Smtp.SmtpClient;

namespace Platform.Identity.Services.PasswordReset;

public sealed class SmtpPasswordResetMailTransport
    : IPasswordResetMailTransport
{
    private static readonly TimeSpan SendTimeout =
        TimeSpan.FromSeconds(20);

    private readonly ILogger<SmtpPasswordResetMailTransport> logger;

    private readonly Func<SmtpClient> clientFactory;

    public SmtpPasswordResetMailTransport(
        ILogger<SmtpPasswordResetMailTransport> logger)
        : this(logger, static () => new SmtpClient())
    {
    }

    internal SmtpPasswordResetMailTransport(
        ILogger<SmtpPasswordResetMailTransport> logger,
        Func<SmtpClient> clientFactory)
    {
        this.logger = logger;
        this.clientFactory = clientFactory;
    }

    public async Task<PasswordResetMailDeliveryResult> SendAsync(
        MailMessage message,
        string host,
        int port,
        NetworkCredential credentials,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidConfiguration(host, port, credentials))
        {
            return PasswordResetMailDeliveryResult
                .InvalidConfiguration();
        }

        if (message.From is not MailAddress sender ||
            !IsValidMessage(message))
        {
            return PasswordResetMailDeliveryResult
                .InvalidMessage();
        }

        using CancellationTokenSource timeout =
            CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken);

        timeout.CancelAfter(SendTimeout);

        try
        {
            MimeMessage mimeMessage =
                CreateMimeMessage(message, sender);

            using SmtpClient client = clientFactory();

            client.SslProtocols =
                SslProtocols.Tls12 | SslProtocols.Tls13;

            client.CheckCertificateRevocation = true;

            await client.ConnectAsync(
                host,
                port,
                SecureSocketOptions.StartTls,
                timeout.Token);

            if (!client.IsConnected || !client.IsSecure)
            {
                logger.LogWarning(
                    "Password reset SMTP secure connection failed.");

                return PasswordResetMailDeliveryResult.Failed();
            }

            if (!client.Capabilities.Contains(
                    SmtpCapability.Authentication))
            {
                logger.LogWarning(
                    "Password reset SMTP authentication is unavailable.");

                return PasswordResetMailDeliveryResult.Failed();
            }

            await client.AuthenticateAsync(
                credentials.UserName,
                credentials.Password,
                timeout.Token);

            if (!client.IsAuthenticated)
            {
                logger.LogWarning(
                    "Password reset SMTP authentication failed.");

                return PasswordResetMailDeliveryResult.Failed();
            }

            timeout.Token.ThrowIfCancellationRequested();

            await client.SendAsync(
                mimeMessage,
                timeout.Token);

            await DisconnectSafelyAsync(
                client,
                timeout.Token);

            return PasswordResetMailDeliveryResult.Delivered();
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested &&
                  timeout.IsCancellationRequested)
        {
            logger.LogWarning(
                "Password reset SMTP delivery timed out.");

            return PasswordResetMailDeliveryResult.TimedOut();
        }
        catch (Exception exception)
            when (IsTransportFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (timeout.IsCancellationRequested)
            {
                logger.LogWarning(
                    "Password reset SMTP delivery timed out.");

                return PasswordResetMailDeliveryResult.TimedOut();
            }

            logger.LogWarning(
                "Password reset SMTP delivery failed.");

            return PasswordResetMailDeliveryResult.Failed();
        }
    }

    private async Task DisconnectSafelyAsync(
        SmtpClient client,
        CancellationToken cancellationToken)
    {
        if (!client.IsConnected)
        {
            return;
        }

        try
        {
            await client.DisconnectAsync(
                true,
                cancellationToken);
        }
        catch (Exception exception)
            when (exception is OperationCanceledException ||
                  IsTransportFailure(exception))
        {
            // The SMTP server has already accepted the message.
            // A failed disconnect must not report a delivery failure.
            logger.LogWarning(
                "Password reset SMTP connection cleanup failed.");
        }
    }

    private static bool IsValidConfiguration(
        string host,
        int port,
        NetworkCredential credentials)
    {
        if (string.IsNullOrWhiteSpace(host) ||
            host.Length > 253 ||
            port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(credentials.UserName) ||
            string.IsNullOrWhiteSpace(credentials.Password))
        {
            return false;
        }

        if (!string.Equals(
                host,
                host.Trim(),
                StringComparison.Ordinal))
        {
            return false;
        }

        UriHostNameType hostType =
            Uri.CheckHostName(host);

        return hostType is UriHostNameType.Dns
            or UriHostNameType.IPv4
            or UriHostNameType.IPv6;
    }

    private static MimeMessage CreateMimeMessage(
        MailMessage message,
        MailAddress sender)
    {
        MailAddress recipient = message.To[0];

        MimeMessage mimeMessage = new();

        mimeMessage.From.Add(
            new MailboxAddress(
                sender.DisplayName,
                sender.Address));

        mimeMessage.To.Add(
            new MailboxAddress(
                recipient.DisplayName,
                recipient.Address));

        mimeMessage.Subject = message.Subject;

        mimeMessage.Body = new TextPart("plain")
        {
            Text = message.Body
        };

        return mimeMessage;
    }

    private static bool IsValidMessage(
        MailMessage message)
    {
        return message.To.Count == 1 &&
               message.CC.Count == 0 &&
               message.Bcc.Count == 0 &&
               message.Attachments.Count == 0 &&
               message.AlternateViews.Count == 0 &&
               !message.IsBodyHtml &&
               !string.IsNullOrWhiteSpace(message.Subject) &&
               !string.IsNullOrWhiteSpace(message.Body);
    }

    private static bool IsTransportFailure(
        Exception exception)
    {
        return exception is SmtpCommandException
            or SmtpProtocolException
            or SslHandshakeException
            or System.Security.Authentication.AuthenticationException
            or MailKit.Security.AuthenticationException
            or ServiceNotConnectedException
            or ServiceNotAuthenticatedException
            or SocketException
            or IOException
            or InvalidOperationException
            or ArgumentException
            or NotSupportedException
            or FormatException;
    }
}
