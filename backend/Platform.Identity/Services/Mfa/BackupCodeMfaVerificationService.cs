using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Mfa;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Services.Audit;
using SessionOptions = Platform.Identity.Options.Sessions.SessionOptions;

namespace Platform.Identity.Services.Mfa;

public sealed class BackupCodeMfaVerificationService(
    IMfaCredentialsStore mfaCredentialsStore,
    ISessionStore sessionStore,
    IBackupCodeRedemptionService redemptionService,
    IdentityAuditProducer audit,
    TimeProvider clock,
    IOptions<MfaLockoutOptions> lockout,
    IOptions<SessionOptions> sessionOptions,
    ILogger<BackupCodeMfaVerificationService> logger)
    : IBackupCodeMfaVerificationService
{
    public async Task<(MfaOutcome Outcome, IssuedSession? Session)>
        VerifyAsync(
            string? rawToken,
            string? code,
            string correlationId,
            CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(code))
        {
            return (MfaOutcome.InvalidRequest, default);
        }

        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return (MfaOutcome.SessionInvalid, default);
        }

        try
        {
            Session? session =
                await sessionStore.FindByTokenAsync(
                    rawToken,
                    ct);

            if (session is not { } pendingSession ||
                !IsSessionActive(pendingSession))
            {
                return (MfaOutcome.SessionInvalid, default);
            }

            if (pendingSession.AuthLevel != AuthLevel.MfaPending)
            {
                return (MfaOutcome.Unauthorized, default);
            }

            (MfaOutcome Outcome,
                IssuedSession? Session,
                bool AttemptLimit) result =
                await VerifyInTransactionAsync(
                    pendingSession,
                    code,
                    correlationId,
                    ct);

            if (result.AttemptLimit)
            {
                await sessionStore.RevokeByTokenAsync(
                    rawToken,
                    CancellationToken.None);

                await audit.MfaVerifyDeniedByAttemptLimitAsync(
                    pendingSession.UserId,
                    correlationId,
                    CancellationToken.None);
            }
            else if (result.Outcome == MfaOutcome.InvalidCode)
            {
                await audit.MfaVerifyFailedAsync(
                    pendingSession.UserId,
                    "invalid_code",
                    correlationId,
                    CancellationToken.None);
            }
            else if (result.Outcome == MfaOutcome.SessionInvalid)
            {
                await audit.MfaVerifyFailedAsync(
                    pendingSession.UserId,
                    "session_inactive",
                    correlationId,
                    CancellationToken.None);
            }

            if (result.Outcome == MfaOutcome.InvalidCode)
            {
                await audit.BackupCodeRejectedAsync(
                    pendingSession.UserId,
                    correlationId,
                    CancellationToken.None);
            }

            return (result.Outcome, result.Session);
        }
        catch (Exception exception) when (
            exception is DbException or
                DbUpdateException or
                CryptographicException)
        {
            ct.ThrowIfCancellationRequested();

            logger.LogError(
                "MFA backup code verification could not be completed.");

            return (MfaOutcome.Unavailable, default);
        }
    }

    private async Task<(
        MfaOutcome Outcome,
        IssuedSession? Session,
        bool AttemptLimit)> VerifyInTransactionAsync(
            Session pendingSession,
            string code,
            string correlationId,
            CancellationToken ct)
    {
        Guid userId = pendingSession.UserId;

        await using IMfaUnitOfWork work =
            await mfaCredentialsStore.BeginAsync(ct);

        DateTimeOffset now = clock.GetUtcNow();

        bool sessionLocked =
            await work.TryLockActiveSessionAsync(
                userId,
                pendingSession.Id,
                AuthLevel.MfaPending,
                now,
                ct);

        if (!sessionLocked ||
            !IsSessionActive(pendingSession))
        {
            return (
                MfaOutcome.SessionInvalid,
                default,
                false);
        }

        MfaOutcome lockOutcome =
            await work.LockBackupCodeVerificationAsync(
                userId,
                clock.GetUtcNow(),
                ct);

        if (lockOutcome != MfaOutcome.Success)
        {
            return (
                lockOutcome,
                default,
                lockOutcome == MfaOutcome.InvalidCode);
        }

        if (!IsSessionActive(pendingSession))
        {
            return (
                MfaOutcome.SessionInvalid,
                default,
                false);
        }

        BackupCodeRedemptionResult redemption =
            await redemptionService.RedeemAsync(
                userId,
                code,
                ct);

        if (redemption.Outcome ==
            BackupCodeRedemptionOutcome.Rejected)
        {
            return await RecordFailedAttemptAsync(
                work,
                userId);
        }

        if (!redemption.IsSuccessful)
        {
            return (
                MfaOutcome.Unavailable,
                default,
                false);
        }

        now = clock.GetUtcNow();

        if (!IsSessionActive(pendingSession))
        {
            return (
                MfaOutcome.SessionInvalid,
                default,
                false);
        }

        bool attemptsReset =
            await work.TryResetBackupCodeAttemptsAsync(
                userId,
                now,
                ct);

        if (!attemptsReset)
        {
            return (
                MfaOutcome.Unavailable,
                default,
                false);
        }

        if (await work.TryReplaceWithActiveSessionAsync(
                userId,
                pendingSession.Id,
                sessionOptions.Value.AbsoluteLifetime,
                now,
                ct) is not { } active)
        {
            return (
                MfaOutcome.SessionInvalid,
                default,
                false);
        }

        AuditWriteResult recorded =
            await audit.MfaVerifiedAsync(
                userId,
                correlationId,
                work.Transaction,
                ct);

        if (!recorded.IsRecorded)
        {
            logger.LogError(
                "MFA backup code verification was rolled back because the audit record could not be stored.");

            return (
                MfaOutcome.Unavailable,
                default,
                false);
        }
        ct.ThrowIfCancellationRequested();

        AuditWriteResult redeemed =
            await audit.BackupCodeRedeemedAsync(
                userId,
                correlationId,
                work.Transaction,
                ct);

        if (!redeemed.IsRecorded)
        {
            logger.LogError(
                "MFA backup code verification was rolled back because the backup code audit record could not be stored.");

            return (
                MfaOutcome.Unavailable,
                default,
                false);
        }

        ct.ThrowIfCancellationRequested();

        await work.CommitAsync(ct);

        IssuedSession issued = new(
            active.RawToken,
            active.Session.SessionHandle,
            active.Session.ExpiresAt);

        return (
            MfaOutcome.Success,
            issued,
            false);
    }

    private async Task<(
        MfaOutcome Outcome,
        IssuedSession? Session,
        bool AttemptLimit)> RecordFailedAttemptAsync(
            IMfaUnitOfWork work,
            Guid userId)
    {
        DateTimeOffset now = clock.GetUtcNow();

        bool locked =
            await mfaCredentialsStore.RecordFailedAttemptAsync(
                userId,
                lockout.Value.MaxFailedAttempts,
                now,
                now.AddMinutes(lockout.Value.LockoutMinutes),
                CancellationToken.None);

        await work.CommitAsync(
            CancellationToken.None);

        return (
            MfaOutcome.InvalidCode,
            default,
            locked);
    }

    private bool IsSessionActive(Session session)
    {
        return session.IsActiveAt(
            clock.GetUtcNow(),
            sessionOptions.Value.ActivityTimeout,
            sessionOptions.Value.MfaPendingTimeout);
    }
}