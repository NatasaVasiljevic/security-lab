using Platform.Identity.Models.Accounts;


namespace Platform.Identity.Models.Accounts;


public sealed record RegisterAccountCommand(string Email, string Password)
{
    public override string ToString() => "RegisterAccountCommand { *** }";
}