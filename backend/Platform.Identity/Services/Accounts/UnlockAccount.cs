using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Platform.Identity.Models.Audit;
using Platform.Identity.Enums.Accounts;
using Platform.Audit.Contracts;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Audit;
using Platform.Identity.Helpers.Accounts;
using Platform.Identity.Models.Accounts;
namespace Platform.Identity.Services.Accounts;

/// <summary>
/// IDN-05: an administrator clears the lockout of one account. A successful unlock clears the password lockout,
/// the MFA lockout (#270) or both (counters and lockout ends) together with the Audit record (lockoutKind
/// password, mfa or both) in one transaction. If any of it fails nothing is stored. The answer is NotLocked (409)
/// only when neither lockout is active.
/// The status and the sessions of the account are not touched. Refusals are recorded in Audit too,
/// but never change anything. Same structure as <see cref="ChangeAccountStatus"/> (IDN-03).
/// </summary>
public sealed partial class UnlockAccount(
    IIdentityContext identity,
    IAccountAdministrationDecision access,
    IAccountStatusStore store,
    ITransactionalAuditWriter audit,
    ICorrelationContext correlation,
    TimeProvider clock,
    ILogger<UnlockAccount> logger)
{
    public async Task<UnlockAccountOutcome> ExecuteAsync(Guid targetId, CancellationToken ct = default)
    {
        var result = await AccountOperation.RunAsync(() => ExecuteCoreAsync(targetId, ct), ct);
        if (result is AccountOperationResult<UnlockAccountOutcome>.Success done)
            return done.Value;
        if (result is AccountOperationResult<UnlockAccountOutcome>.Canceled && ct.IsCancellationRequested)
            return await Task.FromCanceled<UnlockAccountOutcome>(ct);

        logger.LogError("Account unlock could not be completed: a dependency failed.");
        return UnlockAccountOutcome.Unavailable;
    }

    private async Task<UnlockAccountOutcome> ExecuteCoreAsync(Guid targetId, CancellationToken ct)
    {
        var correlationId = ResolveCorrelationId();

        var caller = identity.Current;
        if (caller is null || !caller.IsAuthenticated || caller.UserId is not { } actorId)
            return await RefuseAsync(UnlockAccountOutcome.Unauthenticated, AuditActor.Anonymous,
                AuditOutcome.Denied, targetId, correlationId, "unauthenticated", ct);

        var actor = AuditActor.ForUser(actorId);

        if (!access.CanUnlockAccount(caller))
            return await RefuseAsync(UnlockAccountOutcome.Forbidden, actor,
                AuditOutcome.Denied, targetId, correlationId, "not_administrator", ct);

        // An administrator under a guessing attack must not reopen their own guess budget from a session.
        if (actorId == targetId)
            return await RefuseAsync(UnlockAccountOutcome.SelfChangeNotAllowed, actor,
                AuditOutcome.Failure, targetId, correlationId, "self_change", ct);

        UnlockAccountOutcome refusal;
        string reasonCode;
        {
            await using var work = await store.BeginAsync(ct);

            var account = await work.FindForUpdateAsync(targetId, ct);
            DateTimeOffset? passwordEnd = null;
            DateTimeOffset? mfaEnd = null;
            if (account is not null)
            {
                // One time for both clears, so the two lockouts are judged against the same instant.
                var now = clock.GetUtcNow();
                passwordEnd = await work.ClearLockoutAsync(account, now, ct);
                mfaEnd = await work.ClearMfaLockoutAsync(account.Id, now, ct);
            }

            if (account is null)
            {
                (refusal, reasonCode) = (UnlockAccountOutcome.NotFound, "account_not_found");
            }
            else if (passwordEnd is null && mfaEnd is null)
            {
                (refusal, reasonCode) = (UnlockAccountOutcome.NotLocked, "not_locked");
            }
            else
            {
                var draftResult = IdentityAuditProducer.CreateAccountUnlockedDraft(targetId, passwordEnd, mfaEnd);
                if (draftResult is not AuditMappingResult<AuditEventDraft>.Success created)
                {
                    var reason = draftResult is AuditMappingResult<AuditEventDraft>.Failure failure
                        ? failure.Reason : AuditRejectionCode.InvalidDetailValue;
                    logger.LogError("Account unlock was rolled back: audit data could not be prepared. Reason: {Reason}. CorrelationId: {CorrelationId}",
                        reason, correlationId);
                    return UnlockAccountOutcome.Unavailable;
                }
                var recorded = await audit.WriteAsync(
                    created.Value,
                    new AuditContext(actor, correlationId),
                    work.Transaction, ct);

                // No Audit record, no unlock: leaving the scope without a commit rolls everything back.
                if (!recorded.IsRecorded)
                {
                    logger.LogError("Account unlock was rolled back: Audit write ended as {Status}.", recorded.Status);
                    return UnlockAccountOutcome.Unavailable;
                }

                await work.CommitAsync(ct);
                return UnlockAccountOutcome.Success;
            }
        }

        // The transaction above is closed here, so the refusal gets its own short one.
        return await RefuseAsync(refusal, actor, AuditOutcome.Failure, targetId, correlationId, reasonCode, ct);
    }

    /// <summary>Records a refusal. A refusal changes nothing, so a failed Audit write does not change the answer.</summary>
    private async Task<UnlockAccountOutcome> RefuseAsync(
        UnlockAccountOutcome outcome, AuditActor actor, AuditOutcome auditOutcome,
        Guid targetId, string correlationId, string reasonCode, CancellationToken ct)
    {
        var result = await AccountOperation.RunAsync(async () =>
        {
            await using var work = await store.BeginAsync(ct);
            var recorded = await audit.WriteAsync(
                new AuditEventDraft(
                    AuditEventTypes.AccountUnlocked,
                    auditOutcome,
                    Resource: AccountRef(targetId),
                    Details: new Dictionary<string, string> { ["reasonCode"] = reasonCode }),
                new AuditContext(actor, correlationId),
                work.Transaction, ct);

            if (recorded.IsRecorded)
                await work.CommitAsync(ct);
            else
                logger.LogError("A refused account unlock ({Outcome}) was not recorded: {Status}.", outcome, recorded.Status);
            return true;
        }, ct);
        if (result is AccountOperationResult<bool>.Canceled && ct.IsCancellationRequested)
            return await Task.FromCanceled<UnlockAccountOutcome>(ct);
        if (result is not AccountOperationResult<bool>.Success)
            logger.LogError("A refused account unlock ({Outcome}) was not recorded: a dependency failed.", outcome);

        return outcome;
    }

    private string ResolveCorrelationId() =>
        correlation.CorrelationId is { } id && CorrelationIdPattern().IsMatch(id)
            ? id
            : Guid.NewGuid().ToString("N");

    private static AuditResourceRef AccountRef(Guid accountId) =>
        new(AuditResourceTypes.Account, accountId.ToString("D"));

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationIdPattern();
}
