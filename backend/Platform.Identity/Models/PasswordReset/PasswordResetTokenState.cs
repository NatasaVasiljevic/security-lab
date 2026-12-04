namespace Platform.Identity.Models.PasswordReset;

public sealed record PasswordResetTokenState(
    bool Exists,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    bool IsUsed);
