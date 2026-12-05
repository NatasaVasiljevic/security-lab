using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Enums.Login;
using Platform.Identity.Interfaces.Login;
using Platform.Identity.Models.Login;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Enums.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
namespace Platform.Identity.Services.Login;

/// <summary>
/// US-04: e-mail + password login (DFD process P1). Unknown e-mail, wrong password, missing hash and
/// blocked/archived accounts all return the same InvalidCredentials; only the audit event tells them apart.
/// IDN-22: every auth.login event also carries the client address the caller passes in.
/// </summary>
internal sealed class LoginService(
    ICredentialVerifier credentials,
    ISessionCreator sessions,
    ISessionManager sessionManager,
    IMfaCredentialsStore mfaCredentials,
    IdentityAuditProducer audit,
    IMfaPolicy mfa) : ILoginService
{
    public async Task<LoginResult> ExecuteAsync(
        string? email, string? password, string correlationId, string? sourceAddress = null,
        CancellationToken ct = default)
    {
        if (!IsAcceptable(email, password))
            return await FailAsync(
                LoginOutcome.InvalidRequest, "invalid_request", correlationId, null, sourceAddress, ct);

        var check = await credentials.VerifyAsync(email!, password!, ct);

        // IDN-05: a locked account gets the same answer as a wrong password; only the audit event differs.
        // The caller is not proven to own the account, so it is the target and not the actor.
        if (check.IsLockedOut)
            return await FailAsync(
                LoginOutcome.InvalidCredentials,
                "account_locked",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct);

        if (!check.IsValid)
            return await FailAsync(
                LoginOutcome.InvalidCredentials, "invalid_credentials", correlationId, null, sourceAddress, ct);

        if (check.Status != AccountStatus.Active)
            return await FailAsync(
                LoginOutcome.InvalidCredentials,
                check.Status == AccountStatus.Blocked ? "account_blocked" : "account_archived",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct,
                actorConfirmed: true);

        // #524: a password login without proof of the verified password hash must not reach the session store
        // (fail closed). The verifier always sets it for a valid result, so a missing stamp is a defect, not a user error.
        if (check.CredentialStamp is not { } credentialStamp)
            return await FailAsync(
                LoginOutcome.Unavailable,
                "credential_stamp_missing",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct,
                actorConfirmed: true);

        // IDN-06: without the MFA state the level of the session is unknown, so no session is created.
        bool mfaEnabled;
        try
        {
            mfaEnabled = (await mfaCredentials.GetAsync(check.AccountId, ct))?.MfaEnabled == true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return await FailAsync(
                LoginOutcome.Unavailable,
                "mfa_unavailable",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct,
                actorConfirmed: true);
        }

        // US-19: the role requires MFA, but the account has none yet, so it must enroll before anything else.
        var enrollmentRequired = !mfaEnabled && mfa.IsRequiredFor(check.Role);

        var authLevel = mfaEnabled || enrollmentRequired
            ? AuthLevel.MfaPending
            : AuthLevel.Active;

        SessionCreationResult creation =
            await sessions.CreateForVerifiedCredentialsAsync(credentialStamp, authLevel, ct);

        // The password changed or was reset after it was verified (#524): the old password must not open a session.
        // Same answer as a wrong password; the audit event tells them apart.
        if (creation.Outcome == SessionCreationOutcome.CredentialsOutdated)
            return await FailAsync(
                LoginOutcome.InvalidCredentials,
                "credentials_outdated",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct);

        // The account was blocked or archived after the status check above (IDN-03, SEC-03): same answer as a
        // login that was refused up front, and no session exists that a later reactivation could revive.
        if (creation.Outcome == SessionCreationOutcome.AccountNotActive)
            return await FailAsync(
                LoginOutcome.InvalidCredentials,
                "account_inactive",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct,
                actorConfirmed: true);

        if (creation.Session is not { } session)
            return await FailAsync(
                LoginOutcome.Unavailable,
                "session_unavailable",
                correlationId,
                check.AccountId,
                sourceAddress,
                ct,
                actorConfirmed: true);

        // The session has already been persisted. A disconnected client must not cancel
        // the evidence write for an action that has taken effect.
        var auditResult = await audit.LoginSucceededAsync(
            check.AccountId, correlationId, sourceAddress, CancellationToken.None);
        if (!auditResult.IsRecorded)
        {
            // The client must never receive a session for a login that could not be
            // durably audited. Revoke the already-persisted session by its opaque
            // handle; neither the raw token nor the handle is written to Audit.
            await sessionManager.RevokeSession(
                check.AccountId, session.Handle, CancellationToken.None);
            return new LoginResult(LoginOutcome.Unavailable);
        }

        return new LoginResult(
            LoginOutcome.Success, check.AccountId, session, authLevel == AuthLevel.MfaPending,
            enrollmentRequired);
    }

    private static bool IsAcceptable(string? email, string? password) =>
        !string.IsNullOrWhiteSpace(email) && email.Length <= CredentialVerifier.MaxEmailLength &&
        !string.IsNullOrEmpty(password) && password.Length <= CredentialVerifier.MaxPasswordLength;

    private async Task<LoginResult> FailAsync(
        LoginOutcome outcome,
        string reasonCode,
        string correlationId,
        Guid? confirmedUserId,
        string? sourceAddress,
        CancellationToken cancellationToken,
        bool actorConfirmed = false)
    {
        await audit.LoginFailedAsync(
            reasonCode,
            correlationId,
            confirmedUserId,
            sourceAddress,
            cancellationToken,
            actorConfirmed);
        return new LoginResult(outcome);
    }
}
