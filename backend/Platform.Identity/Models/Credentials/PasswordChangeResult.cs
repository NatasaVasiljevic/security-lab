namespace Platform.Identity.Models.Credentials;

public enum PasswordChangeOutcome
{
    Failed = 0,
    NotAuthenticated = 1,
    InvalidCurrentPassword = 2,
    InvalidNewPassword = 3,
    Success = 4
}

public sealed record PasswordChangeResult(
    PasswordChangeOutcome Outcome)
{
    public bool IsSuccessful =>
        Outcome == PasswordChangeOutcome.Success;
}
