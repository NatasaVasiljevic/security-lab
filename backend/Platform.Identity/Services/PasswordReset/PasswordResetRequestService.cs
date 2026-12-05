using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Services.PasswordReset;

public sealed class PasswordResetRequestService(
    IPasswordResetRequestQueue requestQueue,
    ILogger<PasswordResetRequestService> logger)
    : IPasswordResetRequestService
{
    private const int MaxEmailLength = 254;

    public Task<PasswordResetRequestResult> RequestAsync(
        string email,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<PasswordResetRequestResult>(
                cancellationToken);
        }

        if (email is not { Length: > 0 and <= MaxEmailLength })
        {
            return Task.FromResult(
                PasswordResetRequestResult.InvalidEmail());
        }

        foreach (char character in email)
        {
            if (char.IsControl(character))
            {
                return Task.FromResult(
                    PasswordResetRequestResult.InvalidEmail());
            }
        }

        string normalizedEmail =
            CredentialVerifier.NormalizeEmail(email);

        if (normalizedEmail.Length == 0 ||
            normalizedEmail.Length > MaxEmailLength ||
            !MailAddress.TryCreate(
                normalizedEmail,
                out MailAddress? parsed) ||
            parsed is not MailAddress address ||
            !string.Equals(
                address.Address,
                normalizedEmail,
                StringComparison.Ordinal))
        {
            return Task.FromResult(
                PasswordResetRequestResult.InvalidEmail());
        }

        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            bool queued =
                requestQueue.TryEnqueue(normalizedEmail);

            if (!queued)
            {
                logger.LogWarning(
                    "Password reset request could not be queued.");
            }
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "Password reset request could not be processed.");
        }

        return Task.FromResult(
            PasswordResetRequestResult.Accepted());
    }
}
