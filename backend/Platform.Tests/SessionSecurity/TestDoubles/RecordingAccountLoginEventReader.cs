using Platform.Audit.Contracts;

// IDN-22 TIM 09
namespace Platform.Tests.SessionSecurity.TestDoubles;

/// <summary>
/// Hand-written <see cref="IAccountLoginEventReader"/> that returns fixed events (or a fixed result) and records
/// the arguments, so tests can prove what the source asks the audit trail for and that it adds no filtering of
/// its own.
/// </summary>
internal sealed class RecordingAccountLoginEventReader(params AccountLoginEvent[] events) : IAccountLoginEventReader
{
    public AccountLoginEventReadResult? FixedResult { get; init; }

    public int CallCount { get; private set; }

    public Guid? LastAccountId { get; private set; }

    public DateTimeOffset? LastFromUtc { get; private set; }

    public DateTimeOffset? LastToUtc { get; private set; }

    public AuditOutcome? LastOutcome { get; private set; }

    public int? LastSkip { get; private set; }

    public int? LastTake { get; private set; }

    public Task<AccountLoginEventReadResult> ReadAsync(
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        CallCount++;
        LastAccountId = accountId;
        LastFromUtc = fromUtc;
        LastToUtc = toUtc;
        LastOutcome = outcome;
        LastSkip = skip;
        LastTake = take;

        return Task.FromResult(FixedResult ?? AccountLoginEventReadResult.Ok(events));
    }
}
