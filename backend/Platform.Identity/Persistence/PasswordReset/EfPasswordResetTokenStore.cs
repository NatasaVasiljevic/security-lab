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

    private const long TicksPerMicrosecond = 10;

    private const string AccountForeignKeyConstraint =
        "FK_password_reset_tokens_accounts_user_id";

    public async Task<bool> TrySaveAsync(
        PasswordResetToken token,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!token.IsValid() ||
            token.IsUsed ||
            token.CreatedAt.Offset != TimeSpan.Zero ||
            token.ExpiresAt.Offset != TimeSpan.Zero ||
            token.ExpiresAt == DateTimeOffset.MaxValue)
        {
            return false;
        }

        DateTimeOffset createdAt =
            NormalizeTimestamp(token.CreatedAt);

        DateTimeOffset expiresAt =
            NormalizeTimestamp(token.ExpiresAt);

        if (createdAt == default ||
            expiresAt <= createdAt)
        {
            return false;
        }

        if (HasTrackedToken(token.TokenHash, token.Id))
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
                         {createdAt},
                         {expiresAt},
                         {token.IsUsed},
                         {token.UsedAt})
                    ON CONFLICT DO NOTHING
                    """,
                    cancellationToken);

            return insertedRows == 1;
        }
        catch (PostgresException exception)
            when (!cancellationToken.IsCancellationRequested &&
                  exception.SqlState ==
                      PostgresErrorCodes.ForeignKeyViolation &&
                  exception.ConstraintName ==
                      AccountForeignKeyConstraint)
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
            await dbContext.PasswordResetTokens
                .AsNoTracking()
                .Where(token => token.TokenHash == tokenHash)
                .OrderBy(token => token.Id)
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

        if (!IsValidHash(tokenHash) ||
            now == default ||
            now == DateTimeOffset.MaxValue)
        {
            return false;
        }

        DateTimeOffset utcNow = NormalizeTimestamp(now);

        if (utcNow == default ||
            HasTrackedToken(tokenHash, Guid.Empty))
        {
            return false;
        }

        DateTimeOffset unusedAt = default;

        int updatedRows =
            await dbContext.PasswordResetTokens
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

    private bool HasTrackedToken(
        string tokenHash,
        Guid tokenId)
    {
        return dbContext.ChangeTracker
            .Entries<PasswordResetToken>()
            .Any(entry =>
                entry.Entity.TokenHash == tokenHash ||
                entry.Property(token => token.TokenHash)
                    .OriginalValue == tokenHash ||
                (tokenId != Guid.Empty &&
                 entry.Entity.Id == tokenId));
    }

    private static DateTimeOffset NormalizeTimestamp(
        DateTimeOffset timestamp)
    {
        long utcTicks = timestamp.UtcDateTime.Ticks;

        long normalizedTicks =
            utcTicks - utcTicks % TicksPerMicrosecond;

        return new DateTimeOffset(
            normalizedTicks,
            TimeSpan.Zero);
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
