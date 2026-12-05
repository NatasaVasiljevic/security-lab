// IDN-22 TIM 09
namespace Platform.Audit.Contracts;

/// <summary>
/// IDN-22 / AUD-11: reads the <c>auth.login</c> events of exactly one account, newest first. There is
/// no mode without an account. The account, the time range (both bounds inclusive) and the optional
/// outcome are part of the SQL query, before sorting and paging, so events of other accounts are
/// never read. This contract does no authorization: the caller <b>must</b> pass the account of the
/// server-side session, never a value taken from the request (SEC-01).
/// </summary>
public interface IAccountLoginEventReader
{
    /// <summary>
    /// #326: the largest page one call may read, as in <c>CourseAuditQuery</c>, so a single call never reads the
    /// whole history of an account. The login history (IDN-22) asks for at most 50.
    /// </summary>
    const int MaxTake = 100;

    /// <summary>
    /// Returns at most <paramref name="take"/> events after skipping <paramref name="skip"/>, ordered by
    /// <c>OccurredAt</c> descending and then by event id descending (stable across pages). The bounds are
    /// compared as instants, so a value with a non-zero offset reads the same events as its UTC form.
    /// </summary>
    /// <returns>
    /// <see cref="AccountLoginEventReadResult.Invalid"/> when <paramref name="accountId"/> is empty,
    /// <paramref name="take"/> is not positive or above <see cref="MaxTake"/> (#326), <paramref name="skip"/> is negative or <paramref name="fromUtc"/>
    /// is after <paramref name="toUtc"/> (request validation belongs to the caller); otherwise <c>Ok</c> with the
    /// page. A stored event whose details are not a JSON object is left out. Failures of this contract are
    /// returned as values, never raised (#323); database errors are not handled here.
    /// </returns>
    Task<AccountLoginEventReadResult> ReadAsync(
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default);
}
