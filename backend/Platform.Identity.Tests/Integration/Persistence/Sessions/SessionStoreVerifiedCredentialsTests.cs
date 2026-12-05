using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Enums.Sessions;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Sessions;

/// <summary>
/// IDN-03, IDN-04, #524: <c>ISessionStore.CreateForVerifiedCredentialsAsync</c> over the real identity.accounts and
/// identity.sessions tables (PostgreSQL, Testcontainers). A session is stored only while the account is active and its
/// password hash is still the one the stamp was built from. The concurrency test holds a password change (FOR UPDATE)
/// open, proves that the session creation is waiting behind it, and only then commits the change.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class SessionStoreVerifiedCredentialsTests : IntegrationTestBase
{
    private const string Password = "Str0ng-Password!2026";
    private const string ChangedPassword = "An0ther-Password!2026";
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(15);

    [TestCase(AuthLevel.Active)]
    [TestCase(AuthLevel.MfaPending)]
    public async Task CreateForVerifiedCredentialsAsync_CurrentHash_ShouldStoreTheSession(AuthLevel level)
    {
        // Arrange
        UserAccount account = await AddAccountAsync();
        VerifiedCredentialStamp stamp = await StampOfCurrentHashAsync(account.Id);

        // Act
        StoredSessionCreation result = await CreateAsync(stamp, level);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.Created));
        Assert.That(result.Created?.Session.UserId, Is.EqualTo(account.Id));
        Assert.That(result.Created?.Session.AuthLevel, Is.EqualTo(level));
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task CreateForVerifiedCredentialsAsync_PasswordChangedAfterVerification_ShouldStoreNothing()
    {
        // Arrange
        UserAccount account = await AddAccountAsync();
        VerifiedCredentialStamp staleStamp = await StampOfCurrentHashAsync(account.Id);
        await ChangePasswordAsync(account.Id);

        // Act
        StoredSessionCreation result = await CreateAsync(staleStamp, AuthLevel.Active);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.CredentialsOutdated));
        Assert.That(result.Created, Is.Null);
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Is.Empty);
    }

    [Test]
    public async Task CreateForVerifiedCredentialsAsync_StampOfAnotherAccount_ShouldOnlyServeThatAccount()
    {
        // Arrange
        UserAccount account = await AddAccountAsync();
        UserAccount other = await AddAccountAsync();
        VerifiedCredentialStamp otherStamp = await StampOfCurrentHashAsync(other.Id);

        // Act
        StoredSessionCreation result = await CreateAsync(otherStamp, AuthLevel.Active);

        // Assert: the stamp names the other account, so a session can only be stored for that account.
        Assert.That(result.Created?.Session.UserId, Is.EqualTo(other.Id));
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Is.Empty);
    }

    [Test]
    public async Task CreateForVerifiedCredentialsAsync_StampBuiltFromAnotherAccountsHash_ShouldStoreNothing()
    {
        // Arrange
        UserAccount account = await AddAccountAsync();
        UserAccount other = await AddAccountAsync();
        string otherHash = await ReadPasswordHashAsync(other.Id);
        VerifiedCredentialStamp forged = VerifiedCredentialStamp.From(account.Id, otherHash);

        // Act
        StoredSessionCreation result = await CreateAsync(forged, AuthLevel.Active);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.CredentialsOutdated));
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Is.Empty);
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task CreateForVerifiedCredentialsAsync_AccountNotActive_ShouldStoreNothing(AccountStatus status)
    {
        // Arrange
        UserAccount account = await AddAccountAsync();
        VerifiedCredentialStamp stamp = await StampOfCurrentHashAsync(account.Id);
        await UserTestData.SetStatusAsync(Factory, account.Id, status);

        // Act
        StoredSessionCreation result = await CreateAsync(stamp, AuthLevel.Active);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.AccountNotActive));
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Is.Empty);
    }

    [Test]
    public async Task CreateForVerifiedCredentialsAsync_PasswordChangeCommitsWhileWaitingForTheLock_ShouldStoreNothing()
    {
        // Arrange: a password change holds the account row (FOR UPDATE) and has written the new hash, not committed.
        UserAccount account = await AddAccountAsync();
        VerifiedCredentialStamp stamp = await StampOfCurrentHashAsync(account.Id);
        using IServiceScope changeScope = Factory.Services.CreateScope();
        PlatformIdentityDbContext changeDb = changeScope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        IPasswordHasher hasher = changeScope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        await using IDbContextTransaction change = await changeDb.Database.BeginTransactionAsync();
        UserAccount locked = await changeDb.Accounts
            .FromSqlInterpolated($"SELECT * FROM identity.accounts WHERE id = {account.Id} FOR UPDATE")
            .SingleAsync();
        locked.SetPasswordHash(hasher.Hash(ChangedPassword));
        await changeDb.SaveChangesAsync();

        // Act: the login already verified the old password; its session creation now waits behind the change.
        Task<StoredSessionCreation> creation = Task.Run(() => CreateAsync(stamp, AuthLevel.Active));
        await WaitUntilCreationIsBlockedAsync(creation);
        await change.CommitAsync();
        StoredSessionCreation result = await creation.WaitAsync(WaitLimit);

        // Assert
        Assert.That(result.Outcome, Is.EqualTo(SessionCreationOutcome.CredentialsOutdated));
        Assert.That(await SessionTestData.GetForUserAsync(Factory, account.Id), Is.Empty);
    }

    [Test]
    public void StoredSessionCreation_ToString_ShouldNotContainTheRawToken()
    {
        // Arrange
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Session session = new(
            Guid.NewGuid(), Guid.NewGuid(), [1, 2, 3], Guid.NewGuid(), AuthLevel.Active, now, now.Add(Lifetime));
        StoredSessionCreation created = StoredSessionCreation.Issued(("raw-token-value", session));

        // Act
        string text = created.ToString();

        // Assert
        Assert.That(text, Does.Not.Contain("raw-token-value"));
    }

    private static async Task<UserAccount> AddAccountAsync() =>
        await UserTestData.AddAsync(Factory, $"{Guid.NewGuid():N}@example.com", Password);

    private static async Task<string> ReadPasswordHashAsync(Guid accountId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        PlatformIdentityDbContext db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        UserAccount account = await db.Accounts.AsNoTracking().SingleAsync(a => a.Id == accountId);

        return account.PasswordHash ?? throw new InvalidOperationException($"Account {accountId} has no password hash.");
    }

    private static async Task<VerifiedCredentialStamp> StampOfCurrentHashAsync(Guid accountId) =>
        VerifiedCredentialStamp.From(accountId, await ReadPasswordHashAsync(accountId));

    private static async Task ChangePasswordAsync(Guid accountId)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        PlatformIdentityDbContext db = scope.ServiceProvider.GetRequiredService<PlatformIdentityDbContext>();
        IPasswordHasher hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        UserAccount account = await db.Accounts.SingleAsync(a => a.Id == accountId);
        account.SetPasswordHash(hasher.Hash(ChangedPassword));
        await db.SaveChangesAsync();
    }

    // Each call is its own request: a new scope, so a new DbContext and its own connection.
    private static async Task<StoredSessionCreation> CreateAsync(VerifiedCredentialStamp stamp, AuthLevel level)
    {
        using IServiceScope scope = Factory.Services.CreateScope();
        ISessionStore store = scope.ServiceProvider.GetRequiredService<ISessionStore>();

        return await store.CreateForVerifiedCredentialsAsync(stamp, level, Lifetime, CancellationToken.None);
    }

    // Proves the order: the statement of the session creation is waiting for a lock in PostgreSQL, so it cannot
    // finish before the password change commits.
    private static async Task WaitUntilCreationIsBlockedAsync(Task<StoredSessionCreation> creation)
    {
        await using NpgsqlConnection monitor = new(TestDatabaseFixture.ConnectionString);
        await monitor.OpenAsync();
        DateTimeOffset deadline = DateTimeOffset.UtcNow + WaitLimit;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (creation.IsCompleted)
                Assert.Fail("The session creation finished without waiting for the password change.");

            await using NpgsqlCommand command = new(
                """
                SELECT count(*) FROM pg_stat_activity
                WHERE wait_event_type = 'Lock' AND query ILIKE '%FOR SHARE%' AND pid <> pg_backend_pid()
                """,
                monitor);
            long waiting = (long)(await command.ExecuteScalarAsync() ?? 0L);
            if (waiting > 0)
                return;

            await Task.Delay(25);
        }

        Assert.Fail("The session creation never started waiting for the account lock.");
    }
}
