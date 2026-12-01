using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Platform.Identity.Enums.Login;
using Platform.Api.Interfaces.Identity;
using Platform.Identity.Models.Login;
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
/// Expected refusals and infrastructure failures are represented by login outcomes.
/// Technical failure details are not exposed to the client.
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
        {
            return await FailAsync(
                "oidc_invalid_identity",
                correlationId,
                null,
                ct);
        }

        FederatedLoginResult link;

        try
        {
            link = await linker.ResolveAsync(identity, ct);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                "identity_linking",
                ex,
                correlationId);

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
            logger.LogError(
                "OIDC linker returned an inconsistent result. Correlation: {CorrelationId}",
                correlationId);

            return await FailAsync(
                "oidc_invalid_link_result",
                correlationId,
                null,
                ct,
                outcome: LoginOutcome.Unavailable);
        }

        // IDN-06: without the MFA state the required authentication
        // level is unknown, so no session is created.
        bool mfaEnabled;

        try
        {
            mfaEnabled =
                (await mfaCredentials.GetAsync(accountId, ct))
                ?.MfaEnabled == true;
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                "mfa_state",
                ex,
                correlationId);

            return await FailAsync(
                "mfa_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        // US-19: the same rule as password login.
        // MFA is required when already enabled or required by the role.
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
            // IDN-03: blocked or archived accounts cannot receive sessions.
            // This exception belongs to the existing Sessions contract.
            return await FailAsync(
                "account_inactive",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                "session_creation",
                ex,
                correlationId);

            return await FailAsync(
                "session_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        if (session is null)
        {
            return await FailAsync(
                "session_unavailable",
                correlationId,
                accountId,
                ct,
                actorConfirmed: true,
                outcome: LoginOutcome.Unavailable);
        }

        // No session token is returned to the caller unless the
        // successful login has been durably audited.
        try
        {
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
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                "success_audit",
                ex,
                correlationId);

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
    /// The session token is never returned to the caller in this case.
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
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            logger.LogCritical(
                "OIDC session revocation failed. Failure type: {FailureType}; correlation: {CorrelationId}",
                ex.GetType().Name,
                correlationId);
        }
    }

    /// <summary>
    /// Reads claims from the validated id_token.
    /// MapInboundClaims must be disabled so that "sub"
    /// retains its original claim name.
    /// The issuer comes from the validated claim, never from the request.
    /// </summary>
    internal static ExternalIdentity? ReadIdentity(
        ClaimsPrincipal principal)
    {
        if (principal is null)
        {
            return null;
        }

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
        try
        {
            await audit.LoginFailedAsync(
                reasonCode,
                correlationId,
                confirmedUserId,
                cancellationToken: ct,
                actorConfirmed: actorConfirmed);
        }
        catch (Exception ex) when (IsDatabaseFailure(ex))
        {
            LogDatabaseFailure(
                "failure_audit",
                ex,
                correlationId);

            return new LoginResult(LoginOutcome.Unavailable);
        }

        return new LoginResult(outcome);
    }

    /// <summary>
    /// Recognizes database exceptions, including database failures
    /// wrapped by EF Core in InvalidOperationException.
    /// Unrelated programming errors and cancellation are not suppressed.
    /// </summary>
    private static bool IsDatabaseFailure(Exception exception) =>
        exception is DbException
            or DbUpdateException
            or InvalidOperationException
            {
                InnerException: DbException or DbUpdateException
            };

    /// <summary>
    /// Logs infrastructure failures without exposing exception messages,
    /// credentials, external claims or session tokens.
    /// </summary>
    private void LogDatabaseFailure(
        string operation,
        Exception exception,
        string correlationId)
    {
        logger.LogError(
            "OIDC database operation failed. Operation: {Operation}; failure type: {FailureType}; correlation: {CorrelationId}",
            operation,
            exception.GetType().Name,
            correlationId);
    }
}