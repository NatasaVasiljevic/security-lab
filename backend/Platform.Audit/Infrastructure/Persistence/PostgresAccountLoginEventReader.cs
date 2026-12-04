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
/// #323: a broken contract gives <see cref="AccountLoginEventReadResult.Invalid"/>. Database errors are not
/// handled here; they reach the host, which answers 500, and nothing is returned (fail-closed).
/// </summary>
internal sealed class PostgresAccountLoginEventReader(AuditDbContext context) : IAccountLoginEventReader
{
    internal const string SourceAddressDetail = "sourceAddress";

    public async Task<AccountLoginEventReadResult> ReadAsync(
        Guid accountId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        AuditOutcome? outcome,
        int skip,
        int take,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidRead(accountId, fromUtc, toUtc, skip, take))
            return AccountLoginEventReadResult.Invalid;

        var rows = await BuildQuery(context, accountId, fromUtc, toUtc, outcome, skip, take)
            .ToListAsync(cancellationToken);

        return AccountLoginEventReadResult.Ok(ToEvents(rows));
    }

    private static bool IsValidRead(Guid accountId, DateTimeOffset fromUtc, DateTimeOffset toUtc, int skip, int take) =>
        accountId != Guid.Empty
        && take is > 0 and <= IAccountLoginEventReader.MaxTake
        && skip >= 0
        && fromUtc <= toUtc;

    /// <summary>
    /// #323: maps the selected rows in order. A row whose details are not a JSON object is left out instead of
    /// failing the whole page; the database keeps details as a JSON object, so this is a defensive check only.
    /// </summary>
    internal static IReadOnlyList<AccountLoginEvent> ToEvents(IEnumerable<LoginEventRow> rows)
    {
        var events = new List<AccountLoginEvent>();
        foreach (var row in rows)
        {
            if (TryReadSourceAddress(row.DetailsJson, out var sourceAddress))
                events.Add(new AccountLoginEvent(row.OccurredAt, row.Outcome, sourceAddress));
        }

        return events;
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

    /// <summary>
    /// Reads <c>sourceAddress</c> from stored details (a <c>jsonb</c> column, so always valid JSON). False when the
    /// details are not a JSON object; a missing or non-string address gives <c>null</c>.
    /// </summary>
    internal static bool TryReadSourceAddress(string detailsJson, out string? sourceAddress)
    {
        sourceAddress = null;
        using var details = JsonDocument.Parse(detailsJson);
        if (details.RootElement.ValueKind != JsonValueKind.Object)
            return false;

        if (details.RootElement.TryGetProperty(SourceAddressDetail, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            sourceAddress = value.GetString();
        }

        return true;
    }

    /// <summary>IDN-22: the columns needed for one login event; the details never leave this reader.</summary>
    internal sealed record LoginEventRow(DateTimeOffset OccurredAt, AuditOutcome Outcome, string DetailsJson)
    {
        // AUD-03: the details may hold the full source address.
        public override string ToString() =>
            $"LoginEventRow {{ OccurredAt = {OccurredAt:O}, Outcome = {Outcome} }}";
    }
}
