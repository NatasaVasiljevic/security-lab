namespace Platform.Identity.Enums.Accounts;

public enum ChangeStatusOutcome
{
    Success,
    Unauthenticated,
    Forbidden,
    NotFound,
    InvalidStatus,
    InvalidTransition,
    SelfChangeNotAllowed,
    Unavailable
}
