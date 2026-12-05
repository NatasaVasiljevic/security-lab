using System.Data.Common;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Mfa;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Services.Audit;
using Platform.Identity.Services.Credentials;
using SessionOptions = Platform.Identity.Options.Sessions.SessionOptions;

namespace Platform.Identity.Services.Mfa;

/// <summary>
/// IDN-06: TOTP enrollment (US-17) and the second factor of a login (US-18).
/// A successful change (MFA enabled, or the pending session replaced by a new active one) is one transaction with its Audit record: if the record is
/// not stored, nothing is committed and the answer is <see cref="MfaOutcome.Unavailable"/>.
/// A refusal stays a refusal when its Audit record fails (CONTRACTS.md, producer obligation 2).
/// </summary>
public sealed class MfaService(
    IMfaCredentialsStore mfaCredentialsStore,
    ISessionStore sessionStore,
    IdentityAuditProducer audit,
    TimeProvider clock,
    ITotpSecretProtector secretProtector,
    IOptions<MfaLockoutOptions> lockout,
    IOptions<SessionOptions> sessionOptions,
    ICredentialVerifier credentials,
    ILogger<MfaService> logger,
    IMfaPolicy mfaPolicy,
    ISensitiveChangeSessionRotation sessionRotation) : IMfaService
{
    private const int SecretKeyVersion = 1;
    private static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromMinutes(10);

    private readonly IMfaCredentialsStore _mfaCredentialsStore = mfaCredentialsStore;
    private readonly ISessionStore _sessionStore = sessionStore;
    private readonly IdentityAuditProducer _audit = audit;
    private readonly TimeProvider _clock = clock;
    private readonly ITotpSecretProtector _secretProtector = secretProtector;
    private readonly MfaLockoutOptions _lockout = lockout.Value;
    private readonly SessionOptions _sessionOptions = sessionOptions.Value;
    private readonly ICredentialVerifier _credentials = credentials;
    private readonly ILogger<MfaService> _logger = logger;
    private readonly IMfaPolicy _mfaPolicy = mfaPolicy;
    private readonly ISensitiveChangeSessionRotation _sessionRotation = sessionRotation;

    public async Task<(MfaOutcome Outcome, string? Uri)> EnrollAsync(
        string? rawToken,
        string? password,
        string correlationId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return (MfaOutcome.SessionInvalid, null);

        var session = await _sessionStore.FindByTokenAsync(rawToken, ct);
        if (session is null || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return (MfaOutcome.SessionInvalid, null);
        if (session.AuthLevel != AuthLevel.Active)
            return (MfaOutcome.Unauthorized, null);

        if (string.IsNullOrEmpty(password) || password.Length > CredentialVerifier.MaxPasswordLength)
            return (MfaOutcome.InvalidRequest, null);

        var email = await _mfaCredentialsStore.GetEmailAsync(session.UserId, ct);
        if (email is null)
            return (MfaOutcome.Unavailable, null);

        // IDN-06 (#252) step-up: a session cookie alone must not bind a new authenticator. The password is checked
        // before any MFA state is read or written, so a wrong one never stores a pending enrollment. CredentialVerifier
        // charges the IDN-05 account lockout, so the cookie holder cannot guess passwords here without limit.
        // The check runs without the request's token: the attempt is charged before the hash, so a client that
        // disconnects during it must not skip the lockout update or the refusal record (CONTRACTS.md, obligation 3).
        CredentialResult check;
        try
        {
            check = await _credentials.VerifyAsync(email, password, CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA enrollment step-up could not check the password: the database failed.");
            return (MfaOutcome.Unavailable, null);
        }

        if (check.IsValid && check.AccountId != session.UserId)
        {
            // The e-mail read for the session's account led the verifier to another account. That should never
            // happen, so it is logged apart from ordinary wrong passwords; no e-mail or ids in the message.
            _logger.LogWarning("MFA enrollment step-up: the verified account does not match the session.");
        }

        if (!check.IsValid || check.AccountId != session.UserId)
        {
            // Same answer as every other refusal; only the audit tells a wrong password from a locked account.
            // The attempt is already charged, so the record must not be lost to a cancelled request.
            await _audit.MfaEnrollmentRefusedAsync(
                session.UserId,
                check.IsLockedOut ? "account_locked" : "invalid_password",
                correlationId,
                CancellationToken.None);
            return (MfaOutcome.Unauthorized, null);
        }

        var credentials = await _mfaCredentialsStore.GetAsync(session.UserId, ct);
        if (credentials?.MfaEnabled == true)
            return (MfaOutcome.AlreadyEnabled, null);

        var secret = TotpHelpers.GenerateSecret();
        var encryptedSecret = _secretProtector.Protect(secret);
        try
        {
            // The session and the account were read without a lock. The pending enrollment is stored only while
            // both are still valid, in the same transaction, so a block or revocation in between stores nothing.
            await using var work = await _mfaCredentialsStore.BeginAsync(ct);
            var now = _clock.GetUtcNow();
            if (!await work.TryLockActiveSessionAsync(session.UserId, session.Id, AuthLevel.Active, now, ct))
                return (MfaOutcome.SessionInvalid, null);

            if (!await work.TryCreatePendingAsync(
                    session.UserId, encryptedSecret, SecretKeyVersion, now.Add(EnrollmentLifetime), now, ct))
                return (MfaOutcome.EnrollmentPending, null);

            await work.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA enrollment could not be stored: the database failed.");
            return (MfaOutcome.Unavailable, null);
        }

        // A pending enrollment enables nothing; MFA is enabled only by the confirmation, which is atomic with its
        // record. The pending row is already stored, so the record must not be lost to a cancelled request.
        await _audit.MfaEnrollmentStartedAsync(session.UserId, correlationId, CancellationToken.None);
        return (MfaOutcome.Success, TotpHelpers.GenerateTotpUri(email, secret));
    }

    public async Task<(MfaOutcome Outcome, string? Uri)> EnrollRequiredAsync(
        string? rawToken,
        string correlationId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            return (MfaOutcome.SessionInvalid, null);

        var session = await _sessionStore.FindByTokenAsync(rawToken, ct);
        if (session is null || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return (MfaOutcome.SessionInvalid, null);

        var credentials = await _mfaCredentialsStore.GetAsync(session.UserId, ct);
        if (!await IsRequiredEnrollmentAsync(session, credentials, ct))
            return (MfaOutcome.Unauthorized, null);

        var email = await _mfaCredentialsStore.GetEmailAsync(session.UserId, ct);
        if (email is null)
            return (MfaOutcome.Unavailable, null);

        var secret = TotpHelpers.GenerateSecret();
        var encryptedSecret = _secretProtector.Protect(secret);
        try
        {
            // The session and the account were read without a lock. The pending enrollment is stored only while
            // both are still valid, in the same transaction, so a block or revocation in between stores nothing.
            await using var work = await _mfaCredentialsStore.BeginAsync(ct);
            var now = _clock.GetUtcNow();
            if (!await work.TryLockActiveSessionAsync(session.UserId, session.Id, AuthLevel.MfaPending, now, ct))
                return (MfaOutcome.SessionInvalid, null);

            if (!await work.TryCreatePendingAsync(
                    session.UserId, encryptedSecret, SecretKeyVersion, now.Add(EnrollmentLifetime), now, ct))
                return (MfaOutcome.EnrollmentPending, null);

            await work.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA enrollment could not be stored: the database failed.");
            return (MfaOutcome.Unavailable, null);
        }

        // A pending enrollment enables nothing; MFA is enabled only by the confirmation, which is atomic with its
        // record. The pending row is already stored, so the record must not be lost to a cancelled request.
        await _audit.MfaEnrollmentStartedAsync(session.UserId, correlationId, CancellationToken.None);
        return (MfaOutcome.Success, TotpHelpers.GenerateTotpUri(email, secret));
    }

    public async Task<(MfaOutcome Outcome, RotatedSession? Session)> ConfirmEnrollAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return (MfaOutcome.InvalidRequest, null);

        if (string.IsNullOrWhiteSpace(rawToken))
            return (MfaOutcome.SessionInvalid, null);

        var session = await _sessionStore.FindByTokenAsync(rawToken, ct);
        if (session is null || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return (MfaOutcome.SessionInvalid, null);
        if (session.AuthLevel != AuthLevel.Active)
            return (MfaOutcome.Unauthorized, null);

        var userId = session.UserId;
        // No row yet means confirm without /mfa/enroll: a client error like every other missing enrollment.
        var credentials = await _mfaCredentialsStore.GetAsync(userId, ct);
        if (credentials is null)
            return (await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct), null);
        // The controller answers AlreadyEnabled exactly like a wrong code (401 invalid_mfa). This endpoint has no
        // password step-up, so a different answer would tell a cookie holder whether MFA is on. The branch answers
        // before the TOTP check; that timing difference is accepted (microseconds, not measurable over the network).
        if (credentials.MfaEnabled)
            return (await RefuseEnableAsync(userId, "already_enabled", correlationId, MfaOutcome.AlreadyEnabled, ct), null);

        if (credentials.PendingTotpSecretCiphertext is not { } pendingCiphertext
            || credentials.PendingTotpSecretKeyVersion != SecretKeyVersion
            || credentials.PendingEnrollmentExpiresAt is null
            || credentials.PendingEnrollmentExpiresAt <= _clock.GetUtcNow())
            return (await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct), null);

        string secret;
        try
        {
            secret = _secretProtector.Unprotect(pendingCiphertext);
        }
        catch (CryptographicException)
        {
            return (await RefuseEnableAsync(userId, "invalid_enrollment", correlationId, MfaOutcome.Unavailable, ct), null);
        }

        var result = TotpHelpers.Verify(code, secret);
        if (!result.success || IsReplayed(credentials, result.timeStepMatched))
            return (await RefuseEnableAsync(userId, "invalid_code", correlationId, MfaOutcome.InvalidCode, ct), null);

        var sessionInactive = false;
        var rotationFailed = false;

        // The checks above read the rows without a lock. In the transaction the session and the account are
        // locked and checked again (a block or revocation in between enables nothing), and the conditional UPDATE
        // decides: of two parallel confirmations only one finds MFA still disabled and the same pending enrollment.
        try
        {
            await using var work = await _mfaCredentialsStore.BeginAsync(ct);
            var now = _clock.GetUtcNow();
            if (!await work.TryLockActiveSessionAsync(userId, session.Id, AuthLevel.Active, now, ct))
                sessionInactive = true;
            else if (await work.TryConfirmEnrollmentAsync(userId, pendingCiphertext, result.timeStepMatched, now, ct))
            {
                var recorded = await _audit.MfaEnabledAsync(userId, correlationId, work.Transaction, ct);

                // No Audit record, no MFA: leaving the scope without a commit rolls the change back.
                if (!recorded.IsRecorded)
                {
                    _logger.LogError("MFA enrollment was rolled back: Audit write ended as {Status}.", recorded.Status);
                    return (MfaOutcome.Unavailable, null);
                }

                // IDN-11: enabling MFA is a sensitive change confirmed by re-authentication, so the session
                // is rotated, in this same transaction with its session.rotated record. Either both are committed,
                // or the rollback leaves MFA off, the pending enrollment and the old session as they were.
                var rotated = await _sessionRotation.RotateInTransactionAsync(
                    rawToken, userId, correlationId, work.Transaction, ct);
                if (rotated is null)
                {
                    _logger.LogError("MFA enrollment was rolled back: the session could not be rotated.");
                    rotationFailed = true;
                }
                else
                {
                    await work.CommitAsync(ct);
                    return (MfaOutcome.Success, rotated);
                }
            }
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA enrollment was rolled back: the database failed.");
            return (MfaOutcome.Unavailable, null);
        }

        // The transaction above is closed here; it changed nothing. The session.rotated record of a refused rotation
        // was rolled back with it, so the refusal is recorded here, outside the transaction.
        if (rotationFailed)
            return (await RefuseEnableAsync(
                userId, "session_rotation_failed", correlationId, MfaOutcome.SessionRotationFailed, ct), null);
        return sessionInactive
            ? (await RefuseEnableAsync(userId, "session_inactive", correlationId, MfaOutcome.SessionInvalid, ct), null)
            : (await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct), null);
    }

    public async Task<MfaOutcome> ConfirmEnrollRequiredAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return MfaOutcome.InvalidRequest;

        if (string.IsNullOrWhiteSpace(rawToken))
            return MfaOutcome.SessionInvalid;

        var session = await _sessionStore.FindByTokenAsync(rawToken, ct);
        if (session is null || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return MfaOutcome.SessionInvalid;

        var userId = session.UserId;
        // No row yet means confirm without /mfa/enroll: a client error like every other missing enrollment.
        var credentials = await _mfaCredentialsStore.GetAsync(userId, ct);
        if (!await IsRequiredEnrollmentAsync(session, credentials, ct))
            return MfaOutcome.Unauthorized;
        if (credentials is null)
            return await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct);

        if (credentials.PendingTotpSecretCiphertext is not { } pendingCiphertext
            || credentials.PendingTotpSecretKeyVersion != SecretKeyVersion
            || credentials.PendingEnrollmentExpiresAt is null
            || credentials.PendingEnrollmentExpiresAt <= _clock.GetUtcNow())
            return await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct);

        string secret;
        try
        {
            secret = _secretProtector.Unprotect(pendingCiphertext);
        }
        catch (CryptographicException)
        {
            return await RefuseEnableAsync(userId, "invalid_enrollment", correlationId, MfaOutcome.Unavailable, ct);
        }

        var result = TotpHelpers.Verify(code, secret);
        if (!result.success || IsReplayed(credentials, result.timeStepMatched))
            return await RefuseEnableAsync(userId, "invalid_code", correlationId, MfaOutcome.InvalidCode, ct);

        var sessionInactive = false;

        // The checks above read the rows without a lock. In the transaction the session and the account are
        // locked and checked again (a block or revocation in between enables nothing), and the conditional UPDATE
        // decides: of two parallel confirmations only one finds MFA still disabled and the same pending enrollment.
        try
        {
            await using var work = await _mfaCredentialsStore.BeginAsync(ct);
            var now = _clock.GetUtcNow();
            if (!await work.TryLockActiveSessionAsync(userId, session.Id, AuthLevel.MfaPending, now, ct))
                sessionInactive = true;
            else if (await work.TryConfirmEnrollmentAsync(userId, pendingCiphertext, result.timeStepMatched, now, ct))
            {
                var recorded = await _audit.MfaEnabledAsync(userId, correlationId, work.Transaction, ct);

                // No Audit record, no MFA: leaving the scope without a commit rolls the change back.
                if (!recorded.IsRecorded)
                {
                    _logger.LogError("MFA enrollment was rolled back: Audit write ended as {Status}.", recorded.Status);
                    return MfaOutcome.Unavailable;
                }

                await work.CommitAsync(ct);
                return MfaOutcome.Success;
            }
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA enrollment was rolled back: the database failed.");
            return MfaOutcome.Unavailable;
        }

        // The transaction above is closed here; it changed nothing.
        return sessionInactive
            ? await RefuseEnableAsync(userId, "session_inactive", correlationId, MfaOutcome.SessionInvalid, ct)
            : await RefuseEnableAsync(userId, "no_valid_enrollment", correlationId, MfaOutcome.InvalidCode, ct);
    }

    public async Task<(MfaOutcome Outcome, IssuedSession? Session)> VerifyAsync(
        string? rawToken,
        string? code,
        string correlationId,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            return (MfaOutcome.InvalidRequest, null);
        if (string.IsNullOrWhiteSpace(rawToken))
            return (MfaOutcome.SessionInvalid, null);

        var session = await _sessionStore.FindByTokenAsync(rawToken, ct);
        if (session is null || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return (MfaOutcome.SessionInvalid, null);
        if (session.AuthLevel != AuthLevel.MfaPending)
            return (MfaOutcome.Unauthorized, null);

        var userId = session.UserId;
        var credentials = await _mfaCredentialsStore.GetAsync(userId, ct);
        if (credentials is null || !credentials.MfaEnabled)
            return (MfaOutcome.Unauthorized, null);

        // US-18 lockout: while it lasts no code is checked, not even a correct one. The answer is the same
        // 401 invalid_mfa as for a wrong code, so it does not tell an attacker that the account is locked.
        // TryConsumeTimeStepAsync repeats this condition in its WHERE as the second line of defence.
        if (credentials.MfaLockedUntil is { } lockedUntil && lockedUntil > _clock.GetUtcNow())
        {
            await _sessionStore.RevokeByTokenAsync(rawToken, ct);
            return (await DenyVerifyByAttemptLimitAsync(userId, correlationId), null);
        }

        if (credentials.TotpSecretCiphertext is null
            || credentials.TotpSecretKeyVersion != SecretKeyVersion)
            return (MfaOutcome.Unavailable, null);

        string secret;
        try
        {
            secret = _secretProtector.Unprotect(credentials.TotpSecretCiphertext);
        }
        catch (CryptographicException)
        {
            return (await RefuseVerifyAsync(userId, "invalid_secret", correlationId, MfaOutcome.Unavailable), null);
        }

        var result = TotpHelpers.Verify(code, secret);
        var replayed = result.success && IsReplayed(credentials, result.timeStepMatched);
        if (!result.success || replayed)
        {
            var now = _clock.GetUtcNow();
            var locked = await _mfaCredentialsStore.RecordFailedAttemptAsync(
                userId,
                _lockout.MaxFailedAttempts,
                now,
                now.AddMinutes(_lockout.LockoutMinutes),
                ct);
            if (locked)
                await _sessionStore.RevokeByTokenAsync(rawToken, ct);

            if (locked)
                return (await DenyVerifyByAttemptLimitAsync(userId, correlationId), null);

            return (await RefuseVerifyAsync(
                userId, replayed ? "replayed_code" : "invalid_code", correlationId, MfaOutcome.InvalidCode), null);
        }

        // The check above is only a fast path. The step is consumed, the pending session replaced and the Audit
        // record written in one transaction, and each UPDATE repeats its condition: a parallel request with the same
        // code (also from another pending session of this user) waits for the row and then matches nothing.
        // IDN-11: the replacement is a new session with a new token, so the cookie from before the second factor
        // stops working; a rollback keeps the pending session and stores no new one.
        string refusal;
        MfaOutcome refusalOutcome;
        try
        {
            await using var work = await _mfaCredentialsStore.BeginAsync(ct);
            var now = _clock.GetUtcNow();
            if (!await work.TryLockActiveSessionAsync(userId, session.Id, AuthLevel.MfaPending, now, ct))
            {
                // Blocked, revoked or expired since it was read: nothing is consumed or replaced.
                (refusal, refusalOutcome) = ("session_inactive", MfaOutcome.SessionInvalid);
            }
            else if (!await work.TryConsumeTimeStepAsync(userId, result.timeStepMatched, now, ct))
            {
                (refusal, refusalOutcome) = ("replayed_code", MfaOutcome.InvalidCode);
            }
            else if (await work.TryReplaceWithActiveSessionAsync(
                         userId,
                         session.Id,
                         _sessionOptions.AbsoluteLifetime,
                         now,
                         ct)
                     is not { } active)
            {
                // Revoked or expired in the meantime: leaving without a commit also gives the step back.
                (refusal, refusalOutcome) = ("session_inactive", MfaOutcome.SessionInvalid);
            }
            else
            {
                var recorded = await _audit.MfaVerifiedAsync(userId, correlationId, work.Transaction, ct);

                // No Audit record, no active session: the session stays MfaPending and the step unused.
                if (!recorded.IsRecorded)
                {
                    _logger.LogError("MFA verification was rolled back: Audit write ended as {Status}.", recorded.Status);
                    return (MfaOutcome.Unavailable, null);
                }

                await work.CommitAsync(ct);
                return (MfaOutcome.Success,
                    new IssuedSession(active.RawToken, active.Session.SessionHandle, active.Session.ExpiresAt));
            }
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            _logger.LogError(ex, "MFA verification was rolled back: the database failed.");
            return (MfaOutcome.Unavailable, null);
        }

        // The transaction above is closed here; it changed nothing.
        return (await RefuseVerifyAsync(userId, refusal, correlationId, refusalOutcome), null);
    }

    // A TOTP step can be used once: the same step and every older one are refused.
    private static bool IsReplayed(MfaCredentials credentials, long timeStep) =>
        credentials.LastTotpTimeStep is { } last && timeStep <= last;

    private bool IsSessionActiveAt(Session session, DateTimeOffset now) =>
        session.IsActiveAt(
            now,
            _sessionOptions.ActivityTimeout,
            _sessionOptions.MfaPendingTimeout);

    /// <summary>
    /// US-19: a MfaPending session may enroll only when the role requires MFA and the account has none yet,
    /// so a stolen password cannot replace an authenticator that exists.
    /// </summary>
    private async Task<bool> IsRequiredEnrollmentAsync(Session session, MfaCredentials? credentials, CancellationToken ct)
    {
        if (session.AuthLevel != AuthLevel.MfaPending || !IsSessionActiveAt(session, _clock.GetUtcNow()))
            return false;

        if (credentials?.MfaEnabled == true)
            return false;

        var role = await _mfaCredentialsStore.GetRoleAsync(session.UserId, ct);
        return role is { } r && _mfaPolicy.IsRequiredFor(r);
    }

    /// <summary>A refused confirmation changes nothing, so a failed Audit write does not change the answer.</summary>
    private async Task<MfaOutcome> RefuseEnableAsync(
        Guid userId, string reasonCode, string correlationId, MfaOutcome outcome, CancellationToken ct)
    {
        await _audit.MfaEnableFailedAsync(userId, reasonCode, correlationId, ct);
        return outcome;
    }

    /// <summary>
    /// A refused verification stays refused when its Audit write fails. It may already have counted a failed
    /// attempt or revoked the session, so the record is written with <see cref="CancellationToken.None"/>.
    /// </summary>
    private async Task<MfaOutcome> RefuseVerifyAsync(
        Guid userId, string reasonCode, string correlationId, MfaOutcome outcome)
    {
        await _audit.MfaVerifyFailedAsync(userId, reasonCode, correlationId, CancellationToken.None);
        return outcome;
    }

    /// <summary>
    /// The attempt limit: the same 401 as a wrong code for the caller, Denied with attempt_limit in the audit.
    /// The session may already be revoked, so the record is written with <see cref="CancellationToken.None"/>.
    /// </summary>
    private async Task<MfaOutcome> DenyVerifyByAttemptLimitAsync(Guid userId, string correlationId)
    {
        await _audit.MfaVerifyDeniedByAttemptLimitAsync(userId, correlationId, CancellationToken.None);
        return MfaOutcome.InvalidCode;
    }
}
