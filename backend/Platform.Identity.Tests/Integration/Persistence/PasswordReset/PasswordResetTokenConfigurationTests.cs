using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetTokenConfigurationTests
    : IntegrationTestBase
{
    private const string ValidHash =
        "0123456789ABCDEF0123456789ABCDEF" +
        "0123456789ABCDEF0123456789ABCDEF";

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt =
        CreatedAt.AddMinutes(30);

    [Test]
    public async Task Insert_ValidToken_ShouldPersistAllProperties()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt,
                ExpiresAt);

        // Act
        await InsertAsync(token);

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        // Assert
        Assert.That(persisted, Is.Not.Null);
        Assert.That(persisted?.Id, Is.EqualTo(token.Id));
        Assert.That(persisted?.UserId, Is.EqualTo(user.Id));
        Assert.That(persisted?.TokenHash, Is.EqualTo(ValidHash));
        Assert.That(persisted?.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(persisted?.ExpiresAt, Is.EqualTo(ExpiresAt));
        Assert.That(persisted?.IsUsed, Is.False);
        Assert.That(
            persisted?.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));
        Assert.That(persisted?.IsValid(), Is.True);
    }

    [Test]
    public async Task Insert_UsedToken_ShouldPersistUsageState()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt,
                ExpiresAt);

        DateTimeOffset usedAt = CreatedAt.AddMinutes(5);

        bool markedUsed = token.TryMarkAsUsed(usedAt);

        Assert.That(markedUsed, Is.True);

        // Act
        await InsertAsync(token);

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        // Assert
        Assert.That(persisted, Is.Not.Null);
        Assert.That(persisted?.IsUsed, Is.True);
        Assert.That(persisted?.UsedAt, Is.EqualTo(usedAt));
        Assert.That(persisted?.IsValid(), Is.True);
    }

    [Test]
    public async Task Insert_DuplicateHash_ShouldRejectSecondToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken first =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash);

        PasswordResetToken second =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash);

        await InsertAsync(first);

        // Act & Assert
        DbUpdateException? exception =
            await Assert.ThrowsAsync<DbUpdateException>(
                async () => await InsertAsync(second));

        Assert.That(
            exception?.InnerException,
            Is.TypeOf<PostgresException>());

        Assert.That(
            (exception?.InnerException as PostgresException)?.SqlState,
            Is.EqualTo(PostgresErrorCodes.UniqueViolation));

        Assert.That(
            (exception?.InnerException as PostgresException)?.ConstraintName,
            Is.EqualTo("ux_password_reset_tokens_token_hash"));
    }

    [Test]
    public async Task Insert_NonexistentAccount_ShouldRejectToken()
    {
        // Arrange
        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                Guid.NewGuid(),
                ValidHash);

        // Act & Assert
        DbUpdateException? exception =
            await Assert.ThrowsAsync<DbUpdateException>(
                async () => await InsertAsync(token));

        Assert.That(
            exception?.InnerException,
            Is.TypeOf<PostgresException>());

        Assert.That(
            (exception?.InnerException as PostgresException)?.SqlState,
            Is.EqualTo(PostgresErrorCodes.ForeignKeyViolation));
    }

    [TestCase(0)]
    [TestCase(32)]
    [TestCase(63)]
    public async Task Insert_InvalidHashLength_ShouldRejectToken(
        int length)
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        string invalidHash = new('A', length);

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    invalidHash,
                    CreatedAt,
                    ExpiresAt,
                    false,
                    default),
            "ck_password_reset_tokens_hash_format");
    }

    [TestCase('G')]
    [TestCase('Z')]
    [TestCase('a')]
    [TestCase('f')]
    [TestCase(' ')]
    [TestCase('\uFF21')]
    public async Task Insert_InvalidHashCharacter_ShouldRejectToken(
        char character)
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        string invalidHash =
            new string('A', 63) + character;

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    invalidHash,
                    CreatedAt,
                    ExpiresAt,
                    false,
                    default),
            "ck_password_reset_tokens_hash_format");
    }

    [Test]
    public async Task Insert_EmptyTokenId_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.Empty,
                    user.Id,
                    ValidHash,
                    CreatedAt,
                    ExpiresAt,
                    false,
                    default),
            "ck_password_reset_tokens_valid_ids");
    }

    [TestCase(0)]
    [TestCase(-1)]
    public async Task Insert_InvalidLifetime_ShouldRejectToken(
        int lifetimeMinutes)
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        DateTimeOffset invalidExpiry =
            CreatedAt.AddMinutes(lifetimeMinutes);

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    ValidHash,
                    CreatedAt,
                    invalidExpiry,
                    false,
                    default),
            "ck_password_reset_tokens_valid_lifetime");
    }

    [Test]
    public async Task Insert_DefaultCreationTime_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    ValidHash,
                    default,
                    ExpiresAt,
                    false,
                    default),
            "ck_password_reset_tokens_valid_lifetime");
    }

    [Test]
    public async Task Insert_UnusedTokenWithUsageTime_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        DateTimeOffset invalidUsedAt =
            CreatedAt.AddMinutes(5);

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    ValidHash,
                    CreatedAt,
                    ExpiresAt,
                    false,
                    invalidUsedAt),
            "ck_password_reset_tokens_usage_state");
    }

    [Test]
    public async Task Insert_UsedTokenWithoutUsageTime_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    ValidHash,
                    CreatedAt,
                    ExpiresAt,
                    true,
                    default),
            "ck_password_reset_tokens_usage_state");
    }

    [TestCase(-1)]
    [TestCase(30)]
    [TestCase(31)]
    public async Task Insert_InvalidUsageTime_ShouldRejectToken(
        int minutesAfterCreation)
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        DateTimeOffset invalidUsedAt =
            CreatedAt.AddMinutes(minutesAfterCreation);

        // Act & Assert
        await AssertCheckViolationAsync(
            async () =>
                await PasswordResetTokenDatabaseTestData.InsertRawAsync(
                    Factory,
                    Guid.NewGuid(),
                    user.Id,
                    ValidHash,
                    CreatedAt,
                    ExpiresAt,
                    true,
                    invalidUsedAt),
            "ck_password_reset_tokens_usage_state");
    }

    [Test]
    public async Task DeleteAccount_ExistingToken_ShouldCascadeDelete()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash);

        await InsertAsync(token);

        // Act
        int deletedAccounts =
            await PasswordResetTokenDatabaseTestData.DeleteAccountAsync(
                Factory,
                user.Id);

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        // Assert
        Assert.That(deletedAccounts, Is.EqualTo(1));
        Assert.That(persisted, Is.Null);
    }

    [Test]
    public async Task Migrate_ResetTokenMigration_ShouldBeApplied()
    {
        // Arrange
        PlatformIdentityDbContext db =
            GetService<PlatformIdentityDbContext>();

        // Act
        IEnumerable<string> appliedMigrations =
            await db.Database.GetAppliedMigrationsAsync();

        // Assert
        Assert.That(
            appliedMigrations.Any(
                migration => migration.EndsWith(
                    "_AddPasswordResetTokens",
                    StringComparison.Ordinal)),
            Is.True);
    }

    private static Task<UserAccount> CreateAccountAsync()
    {
        return UserTestData.AddAsync(
            Factory,
            $"{Guid.NewGuid():N}@example.test",
            "StrongPassword123!");
    }

    private static async Task AssertCheckViolationAsync(
        Func<Task> action,
        string expectedConstraint)
    {
        PostgresException? exception =
            await Assert.ThrowsAsync<PostgresException>(
                async () => await action());

        Assert.That(exception, Is.Not.Null);

        Assert.That(
            exception?.SqlState,
            Is.EqualTo(PostgresErrorCodes.CheckViolation));

        Assert.That(
            exception?.ConstraintName,
            Is.EqualTo(expectedConstraint));
    }
}
