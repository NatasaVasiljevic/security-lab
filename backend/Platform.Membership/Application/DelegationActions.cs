using System.Collections.Frozen;
using Platform.Access.Domain.Constants;

namespace Platform.Membership.Application;

/// <summary>
/// ACC-07: radnje kojima se upravlja delegacijama i radnje koje smeju da se delegiraju.
/// Delegirati se sme samo radnja čija prava operacija prihvata delegaciju asistenta, da nastavnik
/// ne bi dao pravo koje ništa ne otvara (review #441, tačka 3). Sve ostalo se odbija, pa nastavnik
/// ne može da preda npr. upis studenata.
/// </summary>
public static class DelegationActions
{
    public const string Grant = "course.member.delegation.grant";
    public const string Revoke = "course.member.delegation.revoke";
    public const string Read = "course.member.delegation.read";
    public const string CourseResourceType = "course";

    /// <summary>Najduže trajanje jedne delegacije (odluka tima).</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromDays(90);

    /// <summary>
    /// Za sada samo audit.events.read: ruta GET /api/courses/{courseId}/audit-events (AUD-06, S-15 #450)
    /// i politika Tima 12 (CourseAuditReadPolicy) puštaju asistenta sa tačno ovom delegacijom
    /// (DelegatedAuditReadHttpTests). lab.read, attempt.read.course i attempt.review jesu u katalogu
    /// Tima 3 sa AllowAssistantDelegation, ali ih LAB i ACC-04 rute još ne prihvataju
    /// (LAB traži laboratory.read, ACC-04 ne prenosi DelegatedActions do AttemptPolicy).
    /// Vlasnik rute dodaje svoju radnju ovde kada njegova ruta prihvati delegaciju, uz test.
    /// </summary>
    public static IReadOnlySet<string> Delegable { get; } = new[]
    {
        AccessActions.AuditEventsRead.Id
    }.ToFrozenSet(StringComparer.Ordinal);

    public static bool IsDelegable(string? action) =>
        action is not null && Delegable.Contains(action);
}
