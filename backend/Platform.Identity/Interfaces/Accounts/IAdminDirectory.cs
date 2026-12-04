namespace Platform.Identity.Interfaces.Accounts;

public interface IAdminDirectory
{
    bool IsAdministrator(Guid userId);
}
