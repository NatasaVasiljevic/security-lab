using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Helpers;

public static class PasswordResetTokenTestData
{
    public static PasswordResetToken Create(
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        bool created = PasswordResetToken.TryCreate(
            userId,
            tokenHash,
            createdAt,
            expiresAt,
            out PasswordResetToken token);

        Assert.That(created, Is.True);

        return token;
    }

    public static PasswordResetToken Create(
        Guid userId,
        string tokenHash)
    {
        DateTimeOffset createdAt = new(
            2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        return Create(
            userId,
            tokenHash,
            createdAt,
            createdAt.AddMinutes(30));
    }
}