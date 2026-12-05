namespace Platform.Api.Contracts.Identity;

public sealed record PasswordChangeRequest(
    string CurrentPassword,
    string NewPassword)
{
    public override string ToString() =>
        "PasswordChangeRequest { *** }";
}