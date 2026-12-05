namespace Platform.Api.Contracts.Identity;

public sealed record CreateAccountRequest(string? Email, string? Password)
{
    public override string ToString() => "CreateAccountRequest { *** }";
}
