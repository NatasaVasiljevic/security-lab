namespace Platform.Identity.Models.Accounts;

/// <param name="Email">The e-mail as typed; the service normalizes it.</param>
/// <param name="Password">Plain text, only hashed. Never logged (see <see cref="ToString"/>).</param>
/// <param name="AdministratorId">
/// Who creates the account (the Audit actor). It comes from the server-side subject that Access already allowed,
/// never from the request body or a header.
/// </param>
public sealed record RegisterAccountCommand(string Email, string Password, Guid AdministratorId)
{
    public override string ToString() => "RegisterAccountCommand { *** }";
}