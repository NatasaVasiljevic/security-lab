using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Persistence.PasswordReset;

public sealed class EfPasswordResetTokenStore(
    PlatformIdentityDbContext dbContext,
    ILogger<EfPasswordResetTokenStore> logger)
    : IPasswordResetTokenStore,
      IPasswordResetTokenConsumption
{
    private const int HashLength = 64;

    public async Task<bool> TrySaveAsync(
        PasswordResetToken token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!token.IsValid() ||
            token.IsUsed ||
            token.CreatedAt.Offset != TimeSpan.Zero ||
            token.ExpiresAt.Offset != TimeSpan.Zero)
        {
            return false;
        }

        try
        {
            int insertedRows =
                await dbContext.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    INSERT INTO identity.password_reset_tokens
                        (id,
                         user_id,
                         token_hash,
                         created_at,
                         expires_at,
                         is_used,
                         used_at)
                    VALUES
                        ({token.Id},
                         {token.UserId},
                         {token.TokenHash},
                         {token.CreatedAt},
                         {token.ExpiresAt},
                         {token.IsUsed},
                         {token.UsedAt})
                    ON CONFLICT (token_hash) DO NOTHING
                    """,
                    cancellationToken);

            return insertedRows == 1;
        }
        catch (PostgresException exception)
            when (!cancellationToken.IsCancellationRequested &&
                  exception.SqlState ==
                      PostgresErrorCodes.ForeignKeyViolation)
        {
            logger.LogWarning(
                "Password reset token could not be persisted because its account does not exist.");

            return false;
        }
    }

    public async Task<PasswordResetTokenState> GetStateAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidHash(tokenHash))
        {
            return MissingTokenState();
        }

        List<PasswordResetToken> tokens =
            await dbContext.Set<PasswordResetToken>()
                .AsNoTracking()
                .Where(token => token.TokenHash == tokenHash)
                .Take(2)
                .ToListAsync(cancellationToken);

        if (tokens.Count != 1)
        {
            return MissingTokenState();
        }

        PasswordResetToken token = tokens[0];

        if (!token.IsValid())
        {
            return MissingTokenState();
        }

        return new PasswordResetTokenState(
            true,
            token.CreatedAt,
            token.ExpiresAt,
            token.IsUsed);
    }

    public async Task<bool> TryConsumeAsync(
        string tokenHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsValidHash(tokenHash) || now == default)
        {
            return false;
        }

        DateTimeOffset utcNow = now.ToUniversalTime();
        DateTimeOffset unusedAt = default;

        int updatedRows =
            await dbContext.Set<PasswordResetToken>()
                .Where(token =>
                    token.TokenHash == tokenHash &&
                    token.Id != Guid.Empty &&
                    token.UserId != Guid.Empty &&
                    token.CreatedAt != default &&
                    token.CreatedAt <= utcNow &&
                    token.ExpiresAt > utcNow &&
                    !token.IsUsed &&
                    token.UsedAt == unusedAt)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(
                            token => token.IsUsed,
                            true)
                        .SetProperty(
                            token => token.UsedAt,
                            utcNow),
                    cancellationToken);

        return updatedRows == 1;
    }

    private static PasswordResetTokenState MissingTokenState()
    {
        return new PasswordResetTokenState(
            false,
            default,
            default,
            false);
    }

    private static bool IsValidHash(string hash)
    {
        if (hash is not { Length: HashLength })
        {
            return false;
        }

        foreach (char character in hash)
        {
            bool isHexDigit =
                character is >= '0' and <= '9'
                or >= 'A' and <= 'F';

            if (!isHexDigit)
            {
                return false;
            }
        }

        return true;
    }
}