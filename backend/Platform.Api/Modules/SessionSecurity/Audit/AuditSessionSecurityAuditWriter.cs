using System.Diagnostics.CodeAnalysis;
using Platform.Api.Modules.SessionSecurity.Sessions;
using Platform.Audit.Contracts;
using Platform.SessionSecurity.Contracts;

// IDN-11 TIM 09
namespace Platform.Api.Modules.SessionSecurity.Audit;

/// <summary>
/// IDN-11 / AUD-01: writes session rotation records to the Audit module (Team 12) as
/// <c>session.rotated</c>, with the user as actor and their account as resource. Returns false
/// when the entry cannot be mapped or the record is not stored, so the rotation fails closed
/// (AUD-10). The draft holds only the trigger and the reason code, never a token, a token hash,
/// a session handle or a chain ID (AUD-03). The Audit module sets the event time.
/// #323: a cancelled call returns false before anything is written. An error raised by the Audit
/// module itself is not intercepted: it reaches the host (500), the rotation does not complete and
/// its chain stays unusable (fail-closed).
/// #485: while <see cref="SessionRotationTransaction"/> holds a caller's transaction, the record is written in
/// that transaction through <see cref="ITransactionalAuditWriter"/>, so it is committed or rolled back with the
/// rotation and the caller's change. After one write there is not recorded, later writes of the same call are
/// skipped (false, no command): a PostgreSQL error may have aborted that transaction, and the caller rolls it back.
/// Every other rotation writes through <see cref="ITrustedAuditWriter"/>.
/// </summary>
internal sealed class AuditSessionSecurityAuditWriter(
    ITrustedAuditWriter writer,
    ITransactionalAuditWriter transactionalWriter,
    SessionRotationTransaction rotationTransaction,
    ILogger<AuditSessionSecurityAuditWriter> logger) : ISessionSecurityAuditWriter
{
    public async ValueTask<bool> TryWriteAsync(
        SessionSecurityAuditEntry entry,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return false;
        }

        if (!TryCreate(entry, out var draft, out var context))
        {
            logger.LogError("Session security audit entry could not be mapped to the audit catalog");
            return false;
        }

        if (rotationTransaction.HasFailedWrite)
        {
            return false;
        }

        var result = rotationTransaction.Current is { } transaction
            ? await transactionalWriter.WriteAsync(draft, context, transaction, cancellationToken)
            : await writer.WriteAsync(draft, context, cancellationToken);
        if (result.IsRecorded)
        {
            return true;
        }

        rotationTransaction.MarkFailedWrite();

        logger.LogError(
            "Audit write failed for {EventType} with status {Status} ({RejectionCode}); correlation {CorrelationId}",
            draft.EventType,
            result.Status,
            result.RejectionCode,
            context.CorrelationId);
        return false;
    }

    private static bool TryCreate(
        SessionSecurityAuditEntry? entry,
        [NotNullWhen(true)] out AuditEventDraft? draft,
        [NotNullWhen(true)] out AuditContext? context)
    {
        draft = null;
        context = null;

        // D1: the subject is the user ID in "D" format; anything else has no audit actor.
        if (entry is null
            || entry.EventType != SessionSecurityAuditEvents.SessionRotated
            || !Guid.TryParseExact(entry.SubjectId, "D", out var userId)
            || userId == Guid.Empty
            || !SessionRotationAuditMapping.TryMapTrigger(entry.Trigger, out var trigger)
            || !SessionRotationAuditMapping.TryMapOutcome(entry.Outcome, out var outcome, out var reasonCode))
        {
            return false;
        }

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [SessionRotationAuditMapping.TriggerDetail] = trigger,
        };
        if (reasonCode is not null)
        {
            details[SessionRotationAuditMapping.ReasonCodeDetail] = reasonCode;
        }

        draft = new AuditEventDraft(
            AuditEventTypes.SessionRotated,
            outcome,
            Resource: new AuditResourceRef(AuditResourceTypes.Account, userId.ToString("D")),
            Details: details);
        context = new AuditContext(AuditActor.ForUser(userId), entry.CorrelationId);
        return true;
    }
}
