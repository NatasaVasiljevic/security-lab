namespace Platform.Api.Contracts.Identity;

public sealed record PasswordResetRequest(
    string Email)
{
    public override string ToString() =>
        "PasswordResetRequest { *** }";
}