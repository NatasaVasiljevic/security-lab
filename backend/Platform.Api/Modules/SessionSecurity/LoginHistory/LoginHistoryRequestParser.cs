using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-22 TIM 09
namespace Platform.Api.Modules.SessionSecurity.LoginHistory;

/// <summary>
/// IDN-22 / SEC-05: turns the raw query-string values into a <see cref="SearchLoginHistoryQuery"/>.
/// Only the format is checked here (length, culture-invariant syntax); ranges and limits are the core's job
/// (<see cref="LoginHistoryQueryValidator"/>). Empty values mean "not set". The rejected value is never
/// returned or logged.
/// </summary>
internal static class LoginHistoryRequestParser
{
    internal const int MaxTimestampLength = 40;

    internal const int MaxNumberLength = 6;

    internal const string SucceededValue = "succeeded";

    internal const string FailedValue = "failed";

    public static bool TryParse(
        string? from,
        string? to,
        string? outcome,
        string? page,
        string? pageSize,
        [NotNullWhen(true)] out SearchLoginHistoryQuery? query)
    {
        query = null;
        if (!TryParseTime(from, out var fromUtc) ||
            !TryParseTime(to, out var toUtc) ||
            !TryParseOutcome(outcome, out var outcomeFilter) ||
            !TryParseNumber(page, out var pageNumber) ||
            !TryParseNumber(pageSize, out var pageSizeNumber))
        {
            return false;
        }

        query = new SearchLoginHistoryQuery(fromUtc, toUtc, outcomeFilter, pageNumber, pageSizeNumber);
        return true;
    }

    private static bool TryParseTime(string? value, out DateTimeOffset? result)
    {
        result = null;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (value.Length > MaxTimestampLength ||
            !DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return false;
        }

        result = parsed;
        return true;
    }

    private static bool TryParseOutcome(string? value, out LoginOutcomeFilter? result)
    {
        result = value switch
        {
            null or "" => null,
            SucceededValue => LoginOutcomeFilter.Succeeded,
            FailedValue => LoginOutcomeFilter.Failed,
            _ => null,
        };

        return string.IsNullOrEmpty(value) || result is not null;
    }

    private static bool TryParseNumber(string? value, out int? result)
    {
        result = null;
        if (string.IsNullOrEmpty(value))
        {
            return true;
        }

        if (value.Length > MaxNumberLength ||
            !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        result = parsed;
        return true;
    }
}
