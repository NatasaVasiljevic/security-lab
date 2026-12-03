namespace Platform.Membership.Domain;

/// <summary>
/// Stabilni razlozi zbog kojih domen članstva odbija operaciju (Result pattern, #323).
/// Kod ne nosi odbijenu vrednost.
/// </summary>
public enum MemberError
{
    CourseRequired,
    AccountRequired,
    ActorRequired,
    UnknownRole,
    NotActive
}
