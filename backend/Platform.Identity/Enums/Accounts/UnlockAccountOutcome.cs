namespace Platform.Identity.Enums.Accounts;

public enum UnlockAccountOutcome
{
    Success,
    Unauthenticated,
    Forbidden,
    NotFound,
    NotLocked,
    SelfChangeNotAllowed,
    Unavailable
}
