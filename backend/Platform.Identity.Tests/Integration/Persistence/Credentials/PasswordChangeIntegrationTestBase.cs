using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Tests.Helpers;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Sessions;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

public abstract class PasswordChangeIntegrationTestBase
    : IntegrationTestBase
{
    protected const string CurrentPassword =
        "BeforeChange123!";

    protected const string NewPassword =
        "AfterChange456!";

    protected const string AnotherPassword =
        "AnotherChange789!";

    protected Task<UserAccount> CreateAccountAsync(
        AccountStatus status = AccountStatus.Active)
    {
        return UserTestData.AddAsync(
            Factory,
            $"password-change-{Guid.NewGuid():N}@example.test",
            CurrentPassword,
            status);
    }

    protected static EfPasswordChangeStore CreateStore(
    IServiceProvider services)
    {
        return new EfPasswordChangeStore(
            services.GetRequiredService<
                PlatformIdentityDbContext>(),
            services.GetRequiredService<
                IPasswordHasher>(),
            services.GetRequiredService<
                IPasswordPolicy>(),
            services.GetRequiredService<
                TimeProvider>(),
            services.GetRequiredService<
                IOptions<SessionOptions>>());
    }

    protected static PasswordChangeService CreateService(
        IServiceProvider services)
    {
        return new PasswordChangeService(
            CreateStore(services),
            services.GetRequiredService<
                IPasswordPolicy>(),
            services.GetRequiredService<
                ILogger<PasswordChangeService>>());
    }

    protected async Task<PasswordChangeOutcome> ChangeAsync(
        Guid userId,
        string currentPassword = CurrentPassword,
        string newPassword = NewPassword,
        CancellationToken cancellationToken = default)
    {
        Guid sessionHandle = Guid.NewGuid();

        if (await GetAsync<UserAccount>(userId) is UserAccount
            { Status: AccountStatus.Active })
        {
            (string RawToken, Session Session) initiating =
                await SessionTestData.CreateAsync(
                    Factory,
                    userId,
                    AuthLevel.Active);

            sessionHandle = initiating.Session.SessionHandle;
        }

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        EfPasswordChangeStore store =
            CreateStore(scope.ServiceProvider);

        return await store.TryChangeForSessionAsync(
            userId,
            sessionHandle,
            currentPassword,
            newPassword,
            cancellationToken);
    }

    protected async Task<Guid> GetSessionHandleAsync(Guid sessionId)
    {
        if (await GetAsync<Session>(sessionId) is Session session)
        {
            return session.SessionHandle;
        }

        Assert.Fail("Expected initiating session was not found.");
        return Guid.Empty;
    }

    protected async Task<Guid> IssueTokenAsync(
        Guid userId)
    {
        IResetTokenGenerator generator =
            GetService<IResetTokenGenerator>();

        IPasswordResetTokenStore store =
            GetService<IPasswordResetTokenStore>();

        TimeProvider clock =
            GetService<TimeProvider>();

        string rawToken =
            generator.GenerateToken();

        bool hashComputed =
            generator.TryComputeHash(
                rawToken,
                out string tokenHash);

        Assert.That(
            hashComputed,
            Is.True);

        DateTimeOffset createdAt =
            clock.GetUtcNow().AddMinutes(-1);

        DateTimeOffset expiresAt =
            createdAt.AddMinutes(30);

        bool created =
            PasswordResetToken.TryCreate(
                userId,
                tokenHash,
                createdAt,
                expiresAt,
                out PasswordResetToken token);

        Assert.That(
            created,
            Is.True);

        bool saved =
            await store.TrySaveAsync(token);

        Assert.That(
            saved,
            Is.True);

        return token.Id;
    }

    protected async Task<Guid> CreateSessionAsync(
        Guid userId,
        AuthLevel authLevel = AuthLevel.Active)
    {
        (string RawToken, Session Session) created =
            await SessionTestData.CreateAsync(
                Factory,
                userId,
                authLevel);

        return created.Session.Id;
    }

    protected async Task AssertPasswordAsync(
        Guid userId,
        string expectedPassword,
        string rejectedPassword)
    {
        IPasswordHasher hasher =
            GetService<IPasswordHasher>();

        if (await GetAsync<UserAccount>(userId)
            is UserAccount account)
        {
            Assert.Multiple(() =>
            {
                Assert.That(
                    hasher.Verify(
                        expectedPassword,
                        account.PasswordHash),
                    Is.True);

                Assert.That(
                    hasher.Verify(
                        rejectedPassword,
                        account.PasswordHash),
                    Is.False);
            });

            return;
        }

        Assert.Fail(
            "Expected account was not found.");
    }

    protected async Task AssertSessionRevocationAsync(
        Guid sessionId,
        bool expectedRevoked)
    {
        if (await GetAsync<Session>(sessionId)
            is Session session)
        {
            Assert.That(
                session.RevokedAt.HasValue,
                Is.EqualTo(expectedRevoked));

            return;
        }

        Assert.Fail(
            "Expected session was not found.");
    }

    protected async Task AssertUnusedTokenAsync(
        Guid tokenId)
    {
        if (await GetAsync<PasswordResetToken>(tokenId)
            is PasswordResetToken token)
        {
            Assert.Multiple(() =>
            {
                Assert.That(
                    token.IsUsed,
                    Is.False);

                Assert.That(
                    token.IsValid(),
                    Is.True);

                Assert.That(
                    token.UsedAt,
                    Is.EqualTo(default(DateTimeOffset)));
            });

            return;
        }

        Assert.Fail(
            "Expected reset token was not found.");
    }
}
