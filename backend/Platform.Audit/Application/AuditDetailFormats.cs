using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Platform.Audit.Contracts;

namespace Platform.Audit.Application;

/// <summary>Value rules for <see cref="AuditDetailFormat"/>.</summary>
internal static partial class AuditDetailFormats
{
    private const int MaxCount = 100_000;
    private const int MaxIpAddressLength = 45;

    private static readonly string[] AccountStatuses = ["active", "blocked", "archived"];
    private static readonly string[] CourseRoles = ["none", "student", "teacher", "assistant"];
    private static readonly string[] AccessDenialReasons =
        ["unauthenticated", "account_not_active", "unknown_action", "no_policy", "policy_denied", "policy_error"];
    private static readonly string[] OutcomeNames = ["success", "denied", "failure"];

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();

    // Same rule as ActionId in Platform.Access; Audit does not reference that module.
    [GeneratedRegex(@"^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex ActionIdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PolicyIdPattern();

    [GeneratedRegex(@"^v[0-9]{1,4}(\.[0-9]{1,4}){0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex PolicyVersionPattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(\.[0-9]{1,7})?Z$", RegexOptions.CultureInvariant)]
    private static partial Regex UtcTimestampPattern();

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,5})$", RegexOptions.CultureInvariant)]
    private static partial Regex CountPattern();

    [GeneratedRegex(@"^[0-9a-fA-F.:]+$", RegexOptions.CultureInvariant)]
    private static partial Regex IpAddressPattern();

    public static bool IsValid(AuditDetailFormat format, string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > AuditEventCatalog.MaxDetailValueLength
            || value.Any(char.IsControl))
            return false;

        return format switch
        {
            AuditDetailFormat.Code => CodePattern().IsMatch(value),
            AuditDetailFormat.ActionId => ActionIdPattern().IsMatch(value),
            AuditDetailFormat.AccountStatus => AccountStatuses.Contains(value, StringComparer.Ordinal),
            AuditDetailFormat.CourseRole => CourseRoles.Contains(value, StringComparer.Ordinal),
            AuditDetailFormat.AccessDenialReason => AccessDenialReasons.Contains(value, StringComparer.Ordinal),
            AuditDetailFormat.PolicyId => PolicyIdPattern().IsMatch(value),
            AuditDetailFormat.PolicyVersion => PolicyVersionPattern().IsMatch(value),
            AuditDetailFormat.Uuid => value.Length == 36
                && Guid.TryParseExact(value, "D", out var id)
                && id != Guid.Empty,
            AuditDetailFormat.OutcomeName => OutcomeNames.Contains(value, StringComparer.Ordinal),
            AuditDetailFormat.UtcTimestamp => IsUtcTimestamp(value),
            AuditDetailFormat.Count => CountPattern().IsMatch(value) && int.Parse(value, CultureInfo.InvariantCulture) <= MaxCount,
            AuditDetailFormat.Sha256 => value.Length == 64 && value.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f'),
            AuditDetailFormat.RevisionNumber => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && number > 0 && value == number.ToString(CultureInfo.InvariantCulture),
            AuditDetailFormat.IpAddress => IsIpAddress(value),
            _ => false
        };
    }

    // IDN-22: hex digits, dots and colons only, so zone ids, brackets, ports and spaces are rejected.
    // IPv4 must round-trip, because IPAddress.TryParse also accepts short forms such as "1".
    private static bool IsIpAddress(string value) =>
        value.Length <= MaxIpAddressLength
        && IpAddressPattern().IsMatch(value)
        && IPAddress.TryParse(value, out var address)
        && (address.AddressFamily == AddressFamily.InterNetworkV6
            || (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == value));

    private static bool IsUtcTimestamp(string value) =>
        UtcTimestampPattern().IsMatch(value)
        && DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out _);
}
