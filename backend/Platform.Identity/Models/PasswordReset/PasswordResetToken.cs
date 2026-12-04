namespace Platform.Identity.Models.PasswordReset;

public sealed class PasswordResetToken
{
    private const int HashLength = 64;

    private PasswordResetToken()
    {
    }

    public Guid Id { get; private set; }

    public Guid UserId { get; private set; }

    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public bool IsUsed { get; private set; }

    public DateTimeOffset UsedAt { get; private set; }

    public static bool TryCreate(
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt,
        out PasswordResetToken token)
    {
        token = new PasswordResetToken();

        if (!HasValidCoreData(
                userId,
                tokenHash,
                createdAt,
                expiresAt))
        {
            return false;
        }

        token.Id = Guid.NewGuid();
        token.UserId = userId;
        token.TokenHash = tokenHash;
        token.CreatedAt = createdAt;
        token.ExpiresAt = expiresAt;

        return true;
    }

    public bool IsValid()
    {
        if (Id == Guid.Empty ||
            !HasValidCoreData(
                UserId,
                TokenHash,
                CreatedAt,
                ExpiresAt))
        {
            return false;
        }

        if (!IsUsed)
        {
            return UsedAt == default;
        }

        return UsedAt >= CreatedAt &&
               UsedAt < ExpiresAt;
    }

    public bool IsExpired(DateTimeOffset now)
    {
        return now >= ExpiresAt;
    }

    public bool CanBeUsed(DateTimeOffset now)
    {
        return IsValid() &&
               !IsUsed &&
               now >= CreatedAt &&
               !IsExpired(now);
    }

    public bool TryMarkAsUsed(DateTimeOffset now)
    {
        if (!CanBeUsed(now))
        {
            return false;
        }

        IsUsed = true;
        UsedAt = now;

        return true;
    }

    private static bool HasValidCoreData(
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt)
    {
        return userId != Guid.Empty &&
               IsValidTokenHash(tokenHash) &&
               createdAt != default &&
               expiresAt > createdAt;
    }

    private static bool IsValidTokenHash(string tokenHash)
    {
        if (tokenHash is not { Length: HashLength })
        {
            return false;
        }

        foreach (char character in tokenHash)
        {
            bool isDigit = character is >= '0' and <= '9';
            bool isUppercaseHex = character is >= 'A' and <= 'F';

            if (!isDigit && !isUppercaseHex)
            {
                return false;
            }
        }

        return true;
    }
}