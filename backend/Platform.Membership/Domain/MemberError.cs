namespace Platform.Membership.Domain;

/// <summary>
/// Stabilni razlozi zbog kojih domen članstva odbija operaciju (Result pattern, #323).
/// Kod ne nosi odbijenu vrednost. Isti kodovi važe i za delegacije (ACC-07), jer su deo istog
/// domena: CourseRequired, AccountRequired (primalac), ActorRequired (ko daje/opoziva) i NotActive.
/// </summary>
public enum MemberError
{
    CourseRequired,
    AccountRequired,
    ActorRequired,
    UnknownRole,
    NotActive,

    // ACC-07: delegacije.
    SelfDelegation,
    ActionRequired,
    ExpiryNotInFuture,
    NotExpired,
    ExpiryAlreadyRecorded
}
