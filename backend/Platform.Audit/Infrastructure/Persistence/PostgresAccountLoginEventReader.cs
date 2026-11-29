using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Platform.Audit.Contracts;

// IDN-22 TIM 09
namespace Platform.Audit.Infrastructure.Persistence;

/// <summary>
/// IDN-22 / AUD-11: EF Core reader of the login events of one account. <c>event_type = 'auth.login'</c>,
/// <c>resource_type = 'Account'</c>, <c>resource_id = @account</c>, the time range (both bounds inclusive)
/// and the optional outcome are always in the SQL, before sorting and paging, so another account's rows
/// are never read or paged (SEC-01). A failed login of an unknown account has no resource and is never
/// returned. Order: <c>occurred_at DESC, id DESC</c>. Only the time, the outcome and the details are
/// selected; the details are read only for the <c>sourceAddress</c> value.
/// </summary>
internal sealed class PostgresAccountLoginEventReader(AuditDbContext context) : IAccountLoginEventReader
{
    internal const string SourceAddressDetail = "sourceAddress";

    public async Task<IReadOnlyList<AccountLoginEvent>> ReadAsync(
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("A login event read needs an account.", nameof(accountId));
        if (take <= 0)
            throw new ArgumentException("A login event read needs a positive page size.", nameof(take));
        if (skip < 0)
            throw new ArgumentException("A login event read cannot skip a negative number of rows.", nameof(skip));
        if (fromUtc > toUtc)
            throw new ArgumentException("The start of the range must not be after its end.", nameof(fromUtc));

        var rows = await BuildQuery(context, accountId, fromUtc, toUtc, outcome, skip, take)
            .ToListAsync(cancellationToken);

        return rows
            .Select(row => new AccountLoginEvent(row.OccurredAt, row.Outcome, ReadSourceAddress(row.DetailsJson)))
            .ToArray();
    }

    internal static IQueryable<LoginEventRow> BuildQuery(
        AuditDbContext context,
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take)
    {
        var resourceId = accountId.ToString();
        // Npgsql writes only offset 0 to timestamptz; the same instant with another offset is still valid input.
        var from = fromUtc.ToUniversalTime();
        var to = toUtc.ToUniversalTime();

        var rows = context.Events.AsNoTracking()
            .Where(row => row.EventType == AuditEventTypes.AuthLogin
                && row.ResourceType == AuditResourceTypes.Account
                && row.ResourceId == resourceId
                && row.OccurredAt >= from
                && row.OccurredAt <= to);

        if (outcome is { } requestedOutcome)
            rows = rows.Where(row => row.Outcome == requestedOutcome);

        return rows
            .OrderByDescending(row => row.OccurredAt)
            .ThenByDescending(row => row.Id)
            .Skip(skip)
            .Take(take)
            .Select(row => new LoginEventRow(row.OccurredAt, row.Outcome, row.DetailsJson));
    }

    private static string? ReadSourceAddress(string detailsJson)
    {
        // Same deserialization as AuditEventRow.ToDomain: stored details are a JSON object of strings.
        var details = JsonSerializer.Deserialize<Dictionary<string, string>>(detailsJson)
            ?? throw new InvalidOperationException("Stored audit details must be a JSON object.");

        return details.GetValueOrDefault(SourceAddressDetail);
    }

    /// <summary>IDN-22: the columns needed for one login event; the details never leave this reader.</summary>
    internal sealed record LoginEventRow(DateTimeOffset OccurredAt, AuditOutcome Outcome, string DetailsJson)
    {
        // AUD-03: the details may hold the full source address.
        public override string ToString() =>
            $"LoginEventRow {{ OccurredAt = {OccurredAt:O}, Outcome = {Outcome} }}";
    }
}
