using Platform.Identity.Models;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Models.Accounts;


namespace Platform.Identity.Interfaces.Accounts;

public interface IAccountRegistration
{
    ValueTask<RegisterAccountResult> RegisterAsync(
        RegisterAccountCommand command,
        CancellationToken cancellationToken = default);
}