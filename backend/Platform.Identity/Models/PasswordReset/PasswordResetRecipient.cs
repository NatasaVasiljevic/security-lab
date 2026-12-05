namespace Platform.Identity.Models.PasswordReset;

public sealed record PasswordResetRecipient(
    bool Exists,
    Guid AccountId,
    string Email)
{
    public static PasswordResetRecipient Unavailable() =>
        new(false, Guid.Empty, string.Empty);
}
