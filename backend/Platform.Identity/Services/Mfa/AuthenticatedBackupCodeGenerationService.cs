using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Options.Sessions;
using Platform.Identity.Services.Credentials;

namespace Platform.Identity.Services.Mfa;

public sealed class AuthenticatedBackupCodeGenerationService(
    ISessionStore sessionStore,
    IMfaCredentialsStore mfaCredentialsStore,
    ICredentialVerifier credentialVerifier,
    IBackupCodeGenerationService generationService,
    TimeProvider clock,
    IOptions<SessionOptions> sessionOptions,
    ILogger<AuthenticatedBackupCodeGenerationService> logger)
    : IAuthenticatedBackupCodeGenerationService
{
    public async Task<BackupCodeGenerationResult> GenerateAsync(
        string? rawToken,
        string? currentPassword,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(rawToken) ||
            string.IsNullOrWhiteSpace(currentPassword) ||
            currentPassword.Length >
                CredentialVerifier.MaxPasswordLength ||
            string.IsNullOrWhiteSpace(correlationId))
        {
            return BackupCodeGenerationResult.Rejected();
        }

        try
        {
            Session? session =
                await sessionStore.FindByTokenAsync(
                    rawToken,
                    cancellationToken);

            if (session is not { } activeSession ||
                activeSession.UserId == Guid.Empty ||
                activeSession.AuthLevel != AuthLevel.Active ||
                !IsSessionActive(activeSession))
            {
                return BackupCodeGenerationResult.Rejected();
            }

            MfaCredentials? credentials =
                await mfaCredentialsStore.GetAsync(
                    activeSession.UserId,
                    cancellationToken);

            if (credentials is not { MfaEnabled: true })
            {
                return BackupCodeGenerationResult.Rejected();
            }

            string? email =
                await mfaCredentialsStore.GetEmailAsync(
                    activeSession.UserId,
                    cancellationToken);

            if (string.IsNullOrWhiteSpace(email))
            {
                return BackupCodeGenerationResult.Rejected();
            }

            CredentialResult verified =
                await credentialVerifier.VerifyAsync(
                    email,
                    currentPassword,
                    cancellationToken);

            if (!verified.IsValid ||
                verified.AccountId != activeSession.UserId ||
                verified.Status != AccountStatus.Active ||
                verified.CredentialStamp is not { } stamp)
            {
                return BackupCodeGenerationResult.Rejected();
            }

            if (!IsSessionActive(activeSession))
            {
                return BackupCodeGenerationResult.Rejected();
            }

            return await generationService
                .GenerateForVerifiedSessionAsync(
                    rawToken,
                    activeSession,
                    stamp,
                    correlationId,
                    cancellationToken);
        }
        catch (Exception exception) when (
            exception is DbException or
                DbUpdateException or
                CryptographicException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            logger.LogWarning(
                "Authenticated MFA backup code generation could not be completed.");

            return BackupCodeGenerationResult.Unavailable();
        }
    }

    private bool IsSessionActive(Session session)
    {
        DateTimeOffset now = clock.GetUtcNow();

        return session.CreatedAt <= now &&
               session.LastActivityAt <= now &&
               session.IsActiveAt(
                   now,
                   sessionOptions.Value.ActivityTimeout,
                   sessionOptions.Value.MfaPendingTimeout);
    }
}