using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Platform.Identity.Enums.Login;
using Platform.Api.Interfaces.Identity;
using Platform.Identity.Models.Login;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Models;
using Platform.Identity.Exceptions.Sessions;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Models.Federation;

namespace Platform.Api.Services.Identity;

/// <summary>
/// IDN-08: validated OIDC principal -> one internal account -> platform session.
/// Every refusal gives the client the same answer; only the audit reason code tells them apart.
/// </summary>
internal sealed class FederatedLoginService(
    IExternalIdentityLinker linker,
    IMfaCredentialsStore mfaCredentials,
    ISessionCreator sessions,
    ISessionManager sessionManager,
    IdentityAuditProducer audit,
    IMfaPolicy mfa) : IFederatedLoginService
{
    public async Task<LoginResult> ExecuteAsync(
        ClaimsPrincipal principal, string correlationId, CancellationToken ct = default)
    {
        var identity = ReadIdentity(principal);
        if (identity is null)
            return await FailAsync("oidc_invalid_identity", correlationId, null, ct);

        var link = await linker.ResolveAsync(identity, ct);
        if (!link.IsSuccess)
            return await FailAsync(ReasonCode(link.Outcome), correlationId, null, ct);

        var accountId = link.AccountId!.Value;

        // IDN-06: without the MFA state the level of the session is unknown, so no session is created.
        bool mfaEnabled;
        try
        {
            mfaEnabled = (await mfaCredentials.GetAsync(accountId, ct))?.MfaEnabled == true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return await FailAsync("mfa_unavailable", correlationId, accountId, ct, actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        // US-19: the same rule as password login: MfaPending when MFA is enabled or the role requires it.
        var enrollmentRequired = !mfaEnabled && mfa.IsRequiredFor(link.Role);
        var authLevel = mfaEnabled || enrollmentRequired
            ? AuthLevel.MfaPending
            : AuthLevel.Active;

        IssuedSession? session;
        try
        {
            session = await sessions.CreateAsync(accountId, authLevel, ct);
        }
        catch (AccountNotActiveException)
        {
            // Blocked or archived account (IDN-03): the provider proved who the caller is, but no session is issued.
            return await FailAsync("account_inactive", correlationId, accountId, ct, actorConfirmed: true);
        }

        if (session is null)
            return await FailAsync("session_unavailable", correlationId, accountId, ct, actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);

        // Same rule as password login: no session for a login that could not be durably audited.
        var auditResult = await audit.LoginSucceededAsync(accountId, correlationId, cancellationToken: CancellationToken.None);
        if (!auditResult.IsRecorded)
        {
            await sessionManager.RevokeSession(accountId, session.Handle, CancellationToken.None);
            return new LoginResult(LoginOutcome.Unavailable);
        }

        return new LoginResult(
            LoginOutcome.Success, accountId, session, authLevel == AuthLevel.MfaPending, enrollmentRequired);
    }

    /// <summary>
    /// Reads the claims of the validated id_token. Needs MapInboundClaims = false, so "sub" keeps its name.
    /// The issuer comes from the claim itself (set by the token handler from the validated "iss"),
    /// never from the request.
    /// </summary>
    internal static ExternalIdentity? ReadIdentity(ClaimsPrincipal principal)
    {
        var subject = principal.FindFirst("sub");
        if (subject is null ||
            string.IsNullOrWhiteSpace(subject.Value) ||
            string.IsNullOrWhiteSpace(subject.Issuer) ||
            subject.Issuer == ClaimsIdentity.DefaultIssuer)
            return null;

        var email = principal.FindFirst("email")?.Value;
        var emailVerified = string.Equals(
            principal.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase);

        return new ExternalIdentity(subject.Issuer, subject.Value, email, emailVerified);
    }

    // Audit reason codes: ^[a-z][a-z0-9_]{0,31}$
    internal static string ReasonCode(FederatedLoginOutcome outcome) => outcome switch
    {
        FederatedLoginOutcome.InvalidIdentity => "oidc_invalid_identity",
        FederatedLoginOutcome.EmailNotVerified => "oidc_email_not_verified",
        FederatedLoginOutcome.NoMatchingAccount => "oidc_no_account",
        FederatedLoginOutcome.AccountAlreadyLinked => "oidc_account_already_linked",
        _ => "oidc_refused"
    };

    private async Task<LoginResult> FailAsync(
        string reasonCode,
        string correlationId,
        Guid? confirmedUserId,
        CancellationToken ct,
        bool actorConfirmed = false,
        LoginOutcome outcome = LoginOutcome.InvalidCredentials)
    {
        await audit.LoginFailedAsync(
            reasonCode, correlationId, confirmedUserId, cancellationToken: ct, actorConfirmed: actorConfirmed);
        return new LoginResult(outcome);
    }
}