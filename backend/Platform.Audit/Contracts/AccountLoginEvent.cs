// IDN-22 TIM 09
namespace Platform.Audit.Contracts;

/// <summary>
/// IDN-22: one <c>auth.login</c> event of an account, as read by <see cref="IAccountLoginEventReader"/>.
/// Allowlist: no actor, correlation id, failure reason or other details.
/// </summary>
/// <param name="OccurredAt">Server time of the event, in UTC.</param>
/// <param name="Outcome">Outcome stored in the audit trail.</param>
/// <param name="SourceAddress">
/// Full source address from the <c>sourceAddress</c> detail, or null when the event has none. It must be
/// masked before it leaves the server (AUD-19).
/// </param>
public sealed record AccountLoginEvent(DateTimeOffset OccurredAt, AuditOutcome Outcome, string? SourceAddress)
{
    // AUD-03 / AUD-19: the full source address must not appear in logs or test output.
    public override string ToString() =>
        $"AccountLoginEvent {{ OccurredAt = {OccurredAt:O}, Outcome = {Outcome} }}";
}
