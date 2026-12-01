using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Api.Enums.Identity;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Models.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Federation;
using Platform.Identity.Exceptions.Sessions;
using Platform.Identity.Interfaces.Federation;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Federation;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Audit;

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
    IMfaPolicy mfa,
    ILogger<FederatedLoginService> logger) : IFederatedLoginService
{
    public async Task<LoginResult> ExecuteAsync(
        ClaimsPrincipal principal,
        string correlationId,
        CancellationToken ct = default)
    {
        var identity = ReadIdentity(principal);

        if (identity is null)
            return await FailAsync(
                "oidc_invalid_identity",
                correlationId,
                null,
                ct);

        FederatedLoginResult link;

        try
        {
            link = await linker.ResolveAsync(identity, ct);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return await FailAsync(
                "oidc_link_unavailable",
                correlationId,
                null,
                ct,
                outcome: LoginOutcome.Unavailable);
                }

        if (!link.IsSuccess)
        {
            return await FailAsync(
                ReasonCode(link.Outcome),
                correlationId,
                null,
                ct);
        }

        if (link.AccountId is not Guid accountId ||
            accountId == Guid.Empty)
        {
            return await FailAsync(
                "oidc_invalid_link_result",
                correlationId,
                null,
                ct,
                outcome: LoginOutcome.Unavailable);
        }

        // IDN-06: without the MFA state the level of the session
        // is unknown, so no session is created.
        bool mfaEnabled;

        try
        {
            mfaEnabled =
                (await mfaCredentials.GetAsync(accountId, ct))
                ?.MfaEnabled == true;
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return await FailAsync(
                "mfa_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        // US-19: the same rule as password login:
        // MfaPending when MFA is enabled or the role requires it.
        var enrollmentRequired =
            !mfaEnabled && mfa.IsRequiredFor(link.Role);

        var authLevel = mfaEnabled || enrollmentRequired
            ? AuthLevel.MfaPending
            : AuthLevel.Active;

        IssuedSession? session;

        try
        {
            session = await sessions.CreateAsync(
                accountId,
                authLevel,
                ct);
        }
        catch (AccountNotActiveException)
        {
            // Blocked or archived account (IDN-03):
            // the provider proved who the caller is,
            // but no session is issued.
            return await FailAsync(
                "account_inactive",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true);
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            return await FailAsync(
                "session_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        if (session is null)
            return await FailAsync(
                "session_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);

        // Same rule as password login:
        // no session is issued to the caller for a login
        // that could not be durably audited.
        var auditResult = await audit.LoginSucceededAsync(
            accountId,
            correlationId,
            cancellationToken: CancellationToken.None);

        if (!auditResult.IsRecorded)
        {
            await RevokeUnauditedSessionAsync(
                accountId,
                session.Handle,
                correlationId);

            return new LoginResult(LoginOutcome.Unavailable);
        }

        return new LoginResult(
            LoginOutcome.Success,
            accountId,
            session,
            authLevel == AuthLevel.MfaPending,
            enrollmentRequired);
    }

    /// <summary>
    /// Attempts to revoke a newly created session when
    /// the successful login could not be durably audited.
    /// No session token or sensitive data is written to the log.
    /// </summary>
    private async Task RevokeUnauditedSessionAsync(
        Guid accountId,
        Guid sessionHandle,
        string correlationId)
    {
        try
        {
            var revoked = await sessionManager.RevokeSession(
                accountId,
                sessionHandle,
                CancellationToken.None);

            if (!revoked)
            {
                logger.LogError(
                    "OIDC session revocation returned false. Correlation: {CorrelationId}",
                    correlationId);
            }
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            logger.LogCritical(
                "OIDC session revocation failed. Failure type: {FailureType}; correlation: {CorrelationId}",
                ex.GetType().Name,
                correlationId);
        }
    }

    /// <summary>
    /// Reads the claims of the validated id_token.
    /// Needs MapInboundClaims = false, so "sub" keeps its name.
    /// The issuer comes from the claim itself
    /// (set by the token handler from the validated "iss"),
    /// never from the request.
    /// </summary>
    internal static ExternalIdentity? ReadIdentity(
        ClaimsPrincipal principal)
    {
        var subject = principal.FindFirst("sub");

        if (subject is null ||
            string.IsNullOrWhiteSpace(subject.Value) ||
            string.IsNullOrWhiteSpace(subject.Issuer) ||
            subject.Issuer == ClaimsIdentity.DefaultIssuer)
        {
            return null;
        }

        var email = principal.FindFirst("email")?.Value;

        var emailVerified = string.Equals(
            principal.FindFirst("email_verified")?.Value,
            "true",
            StringComparison.OrdinalIgnoreCase);

        return new ExternalIdentity(
            subject.Issuer,
            subject.Value,
            email,
            emailVerified);
    }

    // Audit reason codes: ^[a-z][a-z0-9_]{0,31}$
    internal static string ReasonCode(
        FederatedLoginOutcome outcome) => outcome switch
    {
        FederatedLoginOutcome.InvalidIdentity =>
            "oidc_invalid_identity",

        FederatedLoginOutcome.EmailNotVerified =>
            "oidc_email_not_verified",

        FederatedLoginOutcome.NoMatchingAccount =>
            "oidc_no_account",

               FederatedLoginOutcome.AccountAlreadyLinked =>
            "oidc_account_already_linked",

        FederatedLoginOutcome.AccountInactive =>
            "oidc_account_inactive",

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
            reasonCode,
            correlationId,
            confirmedUserId,
            cancellationToken: ct,
            actorConfirmed: actorConfirmed);

        return new LoginResult(outcome);
    }
}