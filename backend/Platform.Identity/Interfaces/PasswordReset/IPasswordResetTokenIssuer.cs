namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetTokenIssuer
{
    Task IssueAsync(
        Guid accountId,
        CancellationToken cancellationToken = default);
}
