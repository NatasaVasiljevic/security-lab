using Microsoft.Extensions.Logging;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class PasswordResetTokenIssuer(
    IResetTokenGenerator tokenGenerator,
    IPasswordResetTokenStore tokenStore,
    IPasswordResetLinkSender linkSender,
    TimeProvider timeProvider,
    ILogger<PasswordResetTokenIssuer> logger)
    : IPasswordResetTokenIssuer
{
    private const int TokenLifetimeMinutes = 30;

    private static readonly TimeSpan TokenLifetime =
        TimeSpan.FromMinutes(TokenLifetimeMinutes);

    public async Task IssueAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (accountId == Guid.Empty)
        {
            return;
        }

        try
        {
            string rawToken = tokenGenerator.GenerateToken();

            if (!tokenGenerator.TryComputeHash(
                    rawToken,
                    out string tokenHash))
            {
                logger.LogWarning(
                    "Password reset token generation failed.");

                return;
            }

            DateTimeOffset createdAt =
                timeProvider.GetUtcNow().ToUniversalTime();

            if (createdAt == default ||
                createdAt >= DateTimeOffset.MaxValue - TokenLifetime)
            {
                logger.LogWarning(
                    "Password reset token lifetime is invalid.");

                return;
            }

            DateTimeOffset expiresAt =
                createdAt.Add(TokenLifetime);

            if (!PasswordResetToken.TryCreate(
                    accountId,
                    tokenHash,
                    createdAt,
                    expiresAt,
                    out PasswordResetToken token))
            {
                logger.LogWarning(
                    "Password reset token creation failed.");

                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool isSaved = await tokenStore.TrySaveAsync(
                token,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (!isSaved)
            {
                logger.LogWarning(
                    "Password reset token could not be persisted.");

                return;
            }

            if (expiresAt <= timeProvider.GetUtcNow())
            {
                logger.LogWarning(
                    "Password reset token expired before delivery.");

                return;
            }

            cancellationToken.ThrowIfCancellationRequested();

            PasswordResetLinkDeliveryResult delivery =
                await linkSender.SendAsync(
                    accountId,
                    rawToken,
                    expiresAt,
                    cancellationToken);

            if (!delivery.IsSuccessful)
            {
                logger.LogWarning(
                    "Password reset link delivery was unsuccessful.");
            }
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "Password reset token issuance could not be completed.");
        }
    }
}
