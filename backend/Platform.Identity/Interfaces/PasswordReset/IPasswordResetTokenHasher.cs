namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetTokenHasher
{
    bool TryComputeHash(
        string token,
        out string tokenHash);
}
