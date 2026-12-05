using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Options.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class SmtpPasswordResetLinkSender(
    IPasswordResetRecipientReader recipientReader,
    IResetTokenGenerator tokenGenerator,
    IOptions<PasswordResetLinkOptions> options,
    TimeProvider timeProvider,
    IPasswordResetMailTransport transport,
    ILogger<SmtpPasswordResetLinkSender> logger)
    : IPasswordResetLinkSender
{
    private const int MaxEmailLength = 254;
    private const int MaxHostLength = 253;
    private const int MaxFrontendUrlLength = 2048;

    public async Task<PasswordResetLinkDeliveryResult> SendAsync(
        Guid accountId,
        string rawToken,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            if (accountId == Guid.Empty ||
                !tokenGenerator.TryComputeHash(rawToken, out _))
            {
                return PasswordResetLinkDeliveryResult.InvalidRequest();
            }

            if (expiresAt <= timeProvider.GetUtcNow())
            {
                return PasswordResetLinkDeliveryResult.TokenExpired();
            }

            PasswordResetLinkOptions settings;

            try
            {
                settings = options.Value;
            }
            catch (InvalidOperationException)
            {
                cancellationToken.ThrowIfCancellationRequested();

                logger.LogWarning(
                    "Password reset email delivery configuration is invalid.");

                return PasswordResetLinkDeliveryResult.InvalidConfiguration();
            }

            PasswordResetSmtpOptions smtp = settings.Smtp;

            if (!IsValidSmtpConfiguration(smtp) ||
                !IsValidEmailAddress(smtp.FromAddress) ||
                !IsValidFrontendUrl(settings.FrontendUrl))
            {
                logger.LogWarning(
                    "Password reset email delivery configuration is invalid.");

                return PasswordResetLinkDeliveryResult.InvalidConfiguration();
            }

            PasswordResetRecipient recipient =
                await recipientReader.FindActiveRecipientAsync(
                    accountId,
                    cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (!recipient.Exists ||
                recipient.AccountId != accountId ||
                !IsValidEmailAddress(recipient.Email))
            {
                return PasswordResetLinkDeliveryResult.RecipientUnavailable();
            }

            if (expiresAt <= timeProvider.GetUtcNow())
            {
                return PasswordResetLinkDeliveryResult.TokenExpired();
            }

            string resetLink = CreateResetLink(
                settings.FrontendUrl,
                rawToken);

            using MailMessage message = CreateMessage(
                smtp.FromAddress,
                recipient.Email,
                resetLink,
                expiresAt);

            NetworkCredential credentials =
                new(smtp.Username, smtp.Password);

            cancellationToken.ThrowIfCancellationRequested();

            PasswordResetMailDeliveryResult delivery =
                await transport.SendAsync(
                    message,
                    smtp.Host,
                    smtp.Port,
                    credentials,
                    cancellationToken);

            PasswordResetLinkDeliveryResult result =
                MapDeliveryResult(delivery);

            if (!result.IsSuccessful)
            {
                logger.LogWarning(
                    "Password reset email delivery was unsuccessful.");
            }

            return result;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "Password reset email delivery could not be completed.");

            return PasswordResetLinkDeliveryResult.Failed();
        }
    }

    private static bool IsValidSmtpConfiguration(
        PasswordResetSmtpOptions smtp)
    {
        if (string.IsNullOrWhiteSpace(smtp.Host) ||
            smtp.Host.Length > MaxHostLength ||
            !string.Equals(
                smtp.Host,
                smtp.Host.Trim(),
                StringComparison.Ordinal) ||
            smtp.Port is < 1 or > 65535 ||
            string.IsNullOrWhiteSpace(smtp.Username) ||
            string.IsNullOrWhiteSpace(smtp.Password))
        {
            return false;
        }

        UriHostNameType hostType =
            Uri.CheckHostName(smtp.Host);

        return hostType is
            UriHostNameType.Dns or
            UriHostNameType.IPv4 or
            UriHostNameType.IPv6;
    }

    private static bool IsValidEmailAddress(
        string email)
    {
        if (string.IsNullOrWhiteSpace(email) ||
            email.Length > MaxEmailLength)
        {
            return false;
        }

        return MailAddress.TryCreate(
                   email,
                   out MailAddress? parsed)
               && parsed is MailAddress address
               && string.Equals(
                   address.Address,
                   email,
                   StringComparison.Ordinal);
    }

    private static bool IsValidFrontendUrl(
        string frontendUrl)
    {
        if (string.IsNullOrWhiteSpace(frontendUrl) ||
            frontendUrl.Length > MaxFrontendUrlLength ||
            frontendUrl.Contains('\\') ||
            frontendUrl.Contains('?') ||
            frontendUrl.Contains('#'))
        {
            return false;
        }

        foreach (char character in frontendUrl)
        {
            if (char.IsWhiteSpace(character) ||
                char.IsControl(character))
            {
                return false;
            }
        }

        if (!Uri.TryCreate(
                frontendUrl,
                UriKind.Absolute,
                out Uri? resetPage) ||
            resetPage is not Uri page)
        {
            return false;
        }

        return page.Scheme == Uri.UriSchemeHttps
               && page.Host.Length > 0
               && page.UserInfo.Length == 0
               && page.Query.Length == 0
               && page.Fragment.Length == 0;
    }

    private static string CreateResetLink(
        string frontendUrl,
        string rawToken)
    {
        UriBuilder builder = new(frontendUrl)
        {
            Fragment =
                $"token={Uri.EscapeDataString(rawToken)}"
        };

        return builder.Uri.AbsoluteUri;
    }

    private static MailMessage CreateMessage(
        string senderEmail,
        string recipientEmail,
        string resetLink,
        DateTimeOffset expiresAt)
    {
        string expiration = expiresAt.UtcDateTime.ToString(
            "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture);

        return new MailMessage(
            senderEmail,
            recipientEmail)
        {
            Subject = "SCUTUM - resetovanje lozinke",
            SubjectEncoding = Encoding.UTF8,
            BodyEncoding = Encoding.UTF8,
            IsBodyHtml = false,
            Body =
                "Primili smo zahtev za resetovanje lozinke.\n\n" +
                "Za postavljanje nove lozinke otvorite link:\n" +
                resetLink + "\n\n" +
                $"Link vazi do {expiration} UTC.\n\n" +
                "Ako niste zahtevali promenu lozinke, " +
                "ignorisite ovu poruku.\n"
        };
    }

    private static PasswordResetLinkDeliveryResult MapDeliveryResult(
        PasswordResetMailDeliveryResult delivery)
    {
        return delivery.Outcome switch
        {
            PasswordResetMailDeliveryOutcome.Delivered =>
                PasswordResetLinkDeliveryResult.Delivered(),

            PasswordResetMailDeliveryOutcome.InvalidConfiguration =>
                PasswordResetLinkDeliveryResult.InvalidConfiguration(),

            PasswordResetMailDeliveryOutcome.InvalidMessage =>
                PasswordResetLinkDeliveryResult.DeliveryFailed(),

            PasswordResetMailDeliveryOutcome.TimedOut =>
                PasswordResetLinkDeliveryResult.TimedOut(),

            PasswordResetMailDeliveryOutcome.Failed =>
                PasswordResetLinkDeliveryResult.DeliveryFailed(),

            _ => PasswordResetLinkDeliveryResult.Failed()
        };
    }
}
