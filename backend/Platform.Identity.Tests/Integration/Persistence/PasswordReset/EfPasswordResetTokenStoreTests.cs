using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class EfPasswordResetTokenStoreTests
    : IntegrationTestBase
{
    private static readonly string ValidHash =
        new('A', 64);

    private static readonly string OtherHash =
        new('B', 64);

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset ExpiresAt =
        CreatedAt.AddMinutes(30);

    private static readonly DateTimeOffset UsedAt =
        CreatedAt.AddMinutes(5);

    [Test]
    public async Task Save_ValidToken_ShouldPersistToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.True);
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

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
    }

    [Test]
    public async Task Save_InvalidToken_ShouldRejectToken()
    {
        // Arrange
        bool created = PasswordResetToken.TryCreate(
            Guid.Empty,
            ValidHash,
            CreatedAt,
            ExpiresAt,
            out PasswordResetToken token);

        Assert.That(created, Is.False);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task Save_UsedToken_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        Assert.That(token.TryMarkAsUsed(UsedAt), Is.True);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task Save_DuplicateHash_ShouldRejectSecondToken()
    {
        // Arrange
        UserAccount firstUser = await CreateAccountAsync();
        UserAccount secondUser = await CreateAccountAsync();

        PasswordResetToken first = CreateToken(firstUser.Id);
        PasswordResetToken second = CreateToken(secondUser.Id);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool firstSaved = await store.TrySaveAsync(first);
            bool secondSaved = await store.TrySaveAsync(second);

            // Assert
            Assert.That(firstSaved, Is.True);
            Assert.That(secondSaved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.EqualTo(1));

            Assert.That(
                await db.PasswordResetTokens
                    .AnyAsync(token => token.Id == first.Id),
                Is.True);
        });
    }

    [Test]
    public async Task Save_SameTokenTwice_ShouldRejectSecondSave()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool firstSaved = await store.TrySaveAsync(token);
            bool secondSaved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(firstSaved, Is.True);
            Assert.That(secondSaved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Save_NonexistentAccount_ShouldRejectToken()
    {
        // Arrange
        PasswordResetToken token = CreateToken(Guid.NewGuid());

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task Save_InfiniteExpiry_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt,
                DateTimeOffset.MaxValue);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task Save_SubMicrosecondLifetime_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt,
                CreatedAt.AddTicks(1));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task Save_SubMicrosecondPrecision_ShouldNormalizeTimestamps()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt.AddTicks(7),
                ExpiresAt.AddTicks(9));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            Assert.That(
                await store.TrySaveAsync(token),
                Is.True);

            PasswordResetTokenState state =
                await store.GetStateAsync(ValidHash);

            // Assert
            Assert.That(state.Exists, Is.True);
            Assert.That(state.CreatedAt, Is.EqualTo(CreatedAt));
            Assert.That(state.ExpiresAt, Is.EqualTo(ExpiresAt));
        });
    }

    [Test]
    public async Task Save_NonUtcTimestamps_ShouldRejectToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        TimeSpan offset = TimeSpan.FromHours(1);

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                user.Id,
                ValidHash,
                CreatedAt.ToOffset(offset),
                ExpiresAt.ToOffset(offset));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);
            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task GetState_ExistingToken_ShouldReturnStoredState()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        await InsertAsync(CreateToken(user.Id));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            PasswordResetTokenState state =
                await store.GetStateAsync(ValidHash);

            // Assert
            Assert.That(state.Exists, Is.True);
            Assert.That(state.CreatedAt, Is.EqualTo(CreatedAt));
            Assert.That(state.ExpiresAt, Is.EqualTo(ExpiresAt));
            Assert.That(state.IsUsed, Is.False);

            Assert.That(
                db.ChangeTracker.Entries<PasswordResetToken>(),
                Is.Empty);
        });
    }

    [Test]
    public async Task GetState_MissingToken_ShouldReturnMissingState()
    {
        // Act
        await WithStoreAsync(async (store, db) =>
        {
            PasswordResetTokenState state =
                await store.GetStateAsync(ValidHash);

            // Assert
            AssertMissingState(state);
        });
    }

    [TestCase("")]
    [TestCase("ABC")]
    [TestCase("invalid-hash")]
    public async Task GetState_InvalidHash_ShouldReturnMissingState(
        string invalidHash)
    {
        // Act
        await WithStoreAsync(async (store, db) =>
        {
            PasswordResetTokenState state =
                await store.GetStateAsync(invalidHash);

            // Assert
            AssertMissingState(state);
        });
    }

    [Test]
    public async Task GetState_LowercaseHash_ShouldReturnMissingState()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        await InsertAsync(CreateToken(user.Id));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            PasswordResetTokenState state =
                await store.GetStateAsync(
                    ValidHash.ToLowerInvariant());

            // Assert
            AssertMissingState(state);
        });
    }

    [Test]
    public async Task Consume_ValidToken_ShouldPersistUsedState()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool consumed =
                await store.TryConsumeAsync(ValidHash, UsedAt);

            // Assert
            Assert.That(consumed, Is.True);

            PasswordResetTokenState state =
                await store.GetStateAsync(ValidHash);

            Assert.That(state.Exists, Is.True);
            Assert.That(state.IsUsed, Is.True);
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted, Is.Not.Null);
        Assert.That(persisted?.IsUsed, Is.True);
        Assert.That(persisted?.UsedAt, Is.EqualTo(UsedAt));
        Assert.That(persisted?.IsValid(), Is.True);
    }

    [Test]
    public async Task Consume_AlreadyConsumedToken_ShouldRejectReplay()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool first =
                await store.TryConsumeAsync(ValidHash, UsedAt);

            bool second =
                await store.TryConsumeAsync(
                    ValidHash,
                    UsedAt.AddMinutes(1));

            // Assert
            Assert.That(first, Is.True);
            Assert.That(second, Is.False);
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted?.UsedAt, Is.EqualTo(UsedAt));
    }

    [TestCase(-1)]
    [TestCase(30)]
    [TestCase(31)]
    public async Task Consume_OutsideValidLifetime_ShouldRejectToken(
        int minutesAfterCreation)
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        DateTimeOffset attemptedAt =
            CreatedAt.AddMinutes(minutesAfterCreation);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool consumed =
                await store.TryConsumeAsync(
                    ValidHash,
                    attemptedAt);

            // Assert
            Assert.That(consumed, Is.False);
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted?.IsUsed, Is.False);
        Assert.That(
            persisted?.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task Consume_AtCreationTime_ShouldSucceed()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        await InsertAsync(CreateToken(user.Id));

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool consumed =
                await store.TryConsumeAsync(
                    ValidHash,
                    CreatedAt);

            // Assert
            Assert.That(consumed, Is.True);
        });
    }

    [Test]
    public async Task Consume_MissingToken_ShouldReturnFalse()
    {
        // Act
        await WithStoreAsync(async (store, db) =>
        {
            bool consumed =
                await store.TryConsumeAsync(ValidHash, UsedAt);

            // Assert
            Assert.That(consumed, Is.False);
        });
    }

    [Test]
    public async Task Consume_ConcurrentRequests_ShouldAllowOnlyOne()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        using WebApplicationFactory<Program> host =
            CreateStoreHost();

        await using AsyncServiceScope firstScope =
            host.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            host.Services.CreateAsyncScope();

        IPasswordResetTokenConsumption firstStore =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenConsumption>();

        IPasswordResetTokenConsumption secondStore =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenConsumption>();

        PlatformIdentityDbContext firstDb =
            firstScope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        PlatformIdentityDbContext secondDb =
            secondScope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        Assert.That(firstDb, Is.Not.SameAs(secondDb));

        // Act
        Task<bool> first =
            firstStore.TryConsumeAsync(ValidHash, UsedAt);

        Task<bool> second =
            secondStore.TryConsumeAsync(ValidHash, UsedAt);

        bool[] results =
            await Task.WhenAll(first, second);

        // Assert
        Assert.That(
            results.Count(result => result),
            Is.EqualTo(1));

        Assert.That(
            results.Count(result => !result),
            Is.EqualTo(1));

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted?.IsUsed, Is.True);
        Assert.That(persisted?.UsedAt, Is.EqualTo(UsedAt));
    }

    [Test]
    public async Task Consume_AnotherUsersToken_ShouldRemainUnchanged()
    {
        // Arrange
        UserAccount firstUser = await CreateAccountAsync();
        UserAccount secondUser = await CreateAccountAsync();

        PasswordResetToken first = CreateToken(firstUser.Id);

        PasswordResetToken second =
            PasswordResetTokenTestData.Create(
                secondUser.Id,
                OtherHash,
                CreatedAt,
                ExpiresAt);

        await InsertAsync(first);
        await InsertAsync(second);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            Assert.That(
                await store.TryConsumeAsync(ValidHash, UsedAt),
                Is.True);

            PasswordResetTokenState otherState =
                await store.GetStateAsync(OtherHash);

            // Assert
            Assert.That(otherState.Exists, Is.True);
            Assert.That(otherState.IsUsed, Is.False);
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(second.Id);

        Assert.That(persisted?.IsUsed, Is.False);
        Assert.That(
            persisted?.UsedAt,
            Is.EqualTo(default(DateTimeOffset)));
    }

    [Test]
    public async Task Save_UnrelatedTrackedChanges_ShouldNotPersistThem()
    {
        // Arrange
        UserAccount owner = await CreateAccountAsync();
        UserAccount unrelated = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(owner.Id);

        string originalHash = unrelated.PasswordHash ?? string.Empty;
        const string pendingHash = "pending-password-hash";

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            UserAccount tracked =
                await TrackAccountAsync(db, unrelated.Id);

            tracked.SetPasswordHash(pendingHash);

            Assert.That(
                db.Entry(tracked)
                    .Property(account => account.PasswordHash)
                    .IsModified,
                Is.True);

            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.True);

            Assert.That(
                db.Entry(tracked).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                tracked.PasswordHash,
                Is.EqualTo(pendingHash));

            UserAccount? persisted =
                await GetAsync<UserAccount>(unrelated.Id);

            Assert.That(
                persisted?.PasswordHash,
                Is.EqualTo(originalHash));
        });
    }

    [Test]
    public async Task Consume_UnrelatedTrackedChanges_ShouldNotPersistThem()
    {
        // Arrange
        UserAccount owner = await CreateAccountAsync();
        UserAccount unrelated = await CreateAccountAsync();

        await InsertAsync(CreateToken(owner.Id));

        string originalHash = unrelated.PasswordHash ?? string.Empty;
        const string pendingHash = "pending-password-hash";

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            UserAccount tracked =
                await TrackAccountAsync(db, unrelated.Id);

            tracked.SetPasswordHash(pendingHash);

            Assert.That(
                db.Entry(tracked)
                    .Property(account => account.PasswordHash)
                    .IsModified,
                Is.True);

            bool consumed =
                await store.TryConsumeAsync(ValidHash, UsedAt);

            // Assert
            Assert.That(consumed, Is.True);

            Assert.That(
                db.Entry(tracked).State,
                Is.EqualTo(EntityState.Modified));

            Assert.That(
                tracked.PasswordHash,
                Is.EqualTo(pendingHash));

            UserAccount? persisted =
                await GetAsync<UserAccount>(unrelated.Id);

            Assert.That(
                persisted?.PasswordHash,
                Is.EqualTo(originalHash));
        });
    }

    [Test]
    public async Task Save_TrackedToken_ShouldRejectWithoutInserting()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            AttachToken(db, token);

            bool saved = await store.TrySaveAsync(token);

            // Assert
            Assert.That(saved, Is.False);

            Assert.That(
                db.Entry(token).State,
                Is.EqualTo(EntityState.Unchanged));

            Assert.That(
                await db.PasswordResetTokens
                    .AsNoTracking()
                    .AnyAsync(entry => entry.Id == token.Id),
                Is.False);
        });
    }

    [Test]
    public async Task Consume_TrackedToken_ShouldRejectWithoutUpdating()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        // Act
        await WithStoreAsync(async (store, db) =>
        {
            PasswordResetToken tracked =
                await TrackTokenAsync(db, token.Id);

            bool consumed =
                await store.TryConsumeAsync(ValidHash, UsedAt);

            // Assert
            Assert.That(consumed, Is.False);
            Assert.That(tracked.IsUsed, Is.False);

            Assert.That(
                db.Entry(tracked).State,
                Is.EqualTo(EntityState.Unchanged));
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted?.IsUsed, Is.False);
    }

    [Test]
    public async Task GetState_StaleTrackedToken_ShouldReturnDatabaseState()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        using WebApplicationFactory<Program> host =
            CreateStoreHost();

        await using AsyncServiceScope firstScope =
            host.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            host.Services.CreateAsyncScope();

        PlatformIdentityDbContext firstDb =
            firstScope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        IPasswordResetTokenConsumption firstStore =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenConsumption>();

        IPasswordResetTokenConsumption secondStore =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordResetTokenConsumption>();

        PasswordResetToken tracked =
            await TrackTokenAsync(firstDb, token.Id);

        // Act
        bool consumed =
            await secondStore.TryConsumeAsync(
                ValidHash,
                UsedAt);

        PasswordResetTokenState state =
            await firstStore.GetStateAsync(ValidHash);

        // Assert
        Assert.That(consumed, Is.True);
        Assert.That(state.Exists, Is.True);
        Assert.That(state.IsUsed, Is.True);
        Assert.That(tracked.IsUsed, Is.False);

        Assert.That(
            firstDb.Entry(tracked).State,
            Is.EqualTo(EntityState.Unchanged));
    }

    [Test]
    public async Task Save_CancelledOperation_ShouldRespectCancellation()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        // Act & Assert
        await WithStoreAsync(async (store, db) =>
        {
            await Assert.ThrowsAsync<OperationCanceledException>(
                async () =>
                    await store.TrySaveAsync(
                        token,
                        cancellation.Token));

            Assert.That(
                await db.PasswordResetTokens.CountAsync(),
                Is.Zero);
        });
    }

    [Test]
    public async Task GetState_CancelledOperation_ShouldRespectCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        // Act & Assert
        await WithStoreAsync(async (store, db) =>
        {
            await Assert.ThrowsAsync<OperationCanceledException>(
                async () =>
                    await store.GetStateAsync(
                        ValidHash,
                        cancellation.Token));
        });
    }

    [Test]
    public async Task Consume_CancelledOperation_ShouldNotUpdateToken()
    {
        // Arrange
        UserAccount user = await CreateAccountAsync();

        PasswordResetToken token = CreateToken(user.Id);

        await InsertAsync(token);

        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        // Act & Assert
        await WithStoreAsync(async (store, db) =>
        {
            await Assert.ThrowsAsync<OperationCanceledException>(
                async () =>
                    await store.TryConsumeAsync(
                        ValidHash,
                        UsedAt,
                        cancellation.Token));
        });

        PasswordResetToken? persisted =
            await GetAsync<PasswordResetToken>(token.Id);

        Assert.That(persisted?.IsUsed, Is.False);
    }

    private static WebApplicationFactory<Program> CreateStoreHost()
    {
        return Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<EfPasswordResetTokenStore>();

                services.AddScoped<IPasswordResetTokenStore>(
                    provider => provider.GetRequiredService<
                        EfPasswordResetTokenStore>());

                services.AddScoped<IPasswordResetTokenConsumption>(
                    provider => provider.GetRequiredService<
                        EfPasswordResetTokenStore>());
            }));
    }

    private static async Task WithStoreAsync(
        Func<
            EfPasswordResetTokenStore,
            PlatformIdentityDbContext,
            Task> action)
    {
        using WebApplicationFactory<Program> host =
            CreateStoreHost();

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        EfPasswordResetTokenStore store =
            scope.ServiceProvider
                .GetRequiredService<EfPasswordResetTokenStore>();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<PlatformIdentityDbContext>();

        await action(store, db);
    }

    private static Task<UserAccount> CreateAccountAsync()
    {
        return UserTestData.AddAsync(
            Factory,
            $"{Guid.NewGuid():N}@example.test",
            "StrongPassword123!");
    }

    private static PasswordResetToken CreateToken(Guid userId)
    {
        return PasswordResetTokenTestData.Create(
            userId,
            ValidHash,
            CreatedAt,
            ExpiresAt);
    }

    private static Task<UserAccount> TrackAccountAsync(
        PlatformIdentityDbContext db,
        Guid userId)
    {
        return db.Accounts.SingleAsync(
            account => account.Id == userId);
    }

    private static Task<PasswordResetToken> TrackTokenAsync(
        PlatformIdentityDbContext db,
        Guid tokenId)
    {
        return db.PasswordResetTokens.SingleAsync(
            token => token.Id == tokenId);
    }

    private static void AttachToken(
        PlatformIdentityDbContext db,
        PasswordResetToken token)
    {
        db.PasswordResetTokens.Attach(token);
    }

    private static void AssertMissingState(
        PasswordResetTokenState state)
    {
        Assert.That(state.Exists, Is.False);

        Assert.That(
            state.CreatedAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(
            state.ExpiresAt,
            Is.EqualTo(default(DateTimeOffset)));

        Assert.That(state.IsUsed, Is.False);
    }
}
