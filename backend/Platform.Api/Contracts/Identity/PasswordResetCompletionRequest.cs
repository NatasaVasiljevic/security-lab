namespace Platform.Api.Contracts.Identity;

public sealed record PasswordResetCompletionRequest(
    string Token,
    string NewPassword)
{
    public override string ToString() =>
        "PasswordResetCompletionRequest { *** }";
}