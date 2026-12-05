using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Audit;

namespace Platform.Identity.Services.Audit;

/// <summary>
/// Maps a persisted password-lockout transition for ITrustedAuditWriter. The caller must load these facts
/// from durable Identity storage, not from a request. No identifier, correlation or time is generated here.
/// </summary>
public static partial class AccountLockoutAuditMapper
{
    public static AuditMappingResult<AccountLockoutAuditMessage> Create(
        Guid eventId, Guid accountId, string? correlationId,
        DateTimeOffset lockoutStartedAt, DateTimeOffset lockoutEnd)
    {
        if (eventId == Guid.Empty)
            return new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.EventIdConflict);
        if (accountId == Guid.Empty)
            return new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.InvalidResource);
        if (correlationId is null || !CorrelationPattern().IsMatch(correlationId))
            return new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.InvalidContext);
        if (lockoutEnd <= lockoutStartedAt)
            return new AuditMappingResult<AccountLockoutAuditMessage>.Failure(AuditRejectionCode.InvalidDetailValue);

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["lockoutKind"] = "password",
            ["lockoutStartedAt"] = Utc(lockoutStartedAt),
            ["lockoutEnd"] = Utc(lockoutEnd)
        }.ToFrozenDictionary(StringComparer.Ordinal);
        var draft = new AuditEventDraft(AuditEventTypes.AccountLocked, AuditOutcome.Success,
            Resource: new AuditResourceRef(AuditResourceTypes.Account, accountId.ToString("D")),
            Details: details, EventId: eventId);
        var context = new AuditContext(AuditActor.ForService(IdentityAuditPrincipal.ServiceActorId), correlationId);
        return new AuditMappingResult<AccountLockoutAuditMessage>.Success(new(draft, context));
    }

    private static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationPattern();
}
