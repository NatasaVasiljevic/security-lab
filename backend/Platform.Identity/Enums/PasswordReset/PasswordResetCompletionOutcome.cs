namespace Platform.Identity.Enums.PasswordReset;

public enum PasswordResetCompletionOutcome
{
    Rejected = 0,
    InvalidPassword = 1,
    Unavailable = 2,
    Completed = 3
}
