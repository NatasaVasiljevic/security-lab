using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

public abstract class PasswordResetCompletionIntegrationTestBase
    : IntegrationTestBase
{
    protected const string OldPassword =
        "BeforeReset123!";

    protected const string NewPassword =
        "AfterReset456!";

    protected const string AnotherPassword =
        "AnotherReset789!";

    protected static async Task<UserAccount> CreateAccountAsync(
        AccountStatus status = AccountStatus.Active)
    {
        return await UserTestData.AddAsync(
            Factory,
            $"reset-completion-{Guid.NewGuid():N}@example.test",
            OldPassword,
            status);
    }

    protected static async Task<IssuedResetToken> IssueTokenAsync(
        Guid accountId,
        int createdMinutesAgo = 1,
        int lifetimeMinutes = 30)
    {
        IResetTokenGenerator generator =
            GetService<IResetTokenGenerator>();

        IPasswordResetTokenStore store =
            GetService<IPasswordResetTokenStore>();

        TimeProvider clock =
            GetService<TimeProvider>();

        string rawToken =
            generator.GenerateToken();

        bool hashed =
            generator.TryComputeHash(
                rawToken,
                out string tokenHash);

        Assert.That(hashed, Is.True);

        DateTimeOffset createdAt =
            clock.GetUtcNow()
                .AddMinutes(-createdMinutesAgo);

        DateTimeOffset expiresAt =
            createdAt.AddMinutes(lifetimeMinutes);

        bool created =
            PasswordResetToken.TryCreate(
                accountId,
                tokenHash,
                createdAt,
                expiresAt,
                out PasswordResetToken token);

        Assert.That(created, Is.True);

        bool saved =
            await store.TrySaveAsync(token);

        Assert.That(saved, Is.True);

        return new IssuedResetToken(
            token.Id,
            accountId,
            rawToken,
            tokenHash);
    }

    protected static async Task AssertPasswordAsync(
        Guid accountId,
        string expectedPassword,
        string rejectedPassword)
    {
        IPasswordHasher hasher =
            GetService<IPasswordHasher>();

        if (await GetAsync<UserAccount>(accountId)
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

    protected static async Task AssertTokenStateAsync(
        Guid tokenId,
        bool expectedUsed)
    {
        if (await GetAsync<PasswordResetToken>(tokenId)
            is PasswordResetToken token)
        {
            Assert.Multiple(() =>
            {
                Assert.That(
                    token.IsUsed,
                    Is.EqualTo(expectedUsed));

                Assert.That(
                    token.IsValid(),
                    Is.True);

                Assert.That(
                    token.UsedAt != default,
                    Is.EqualTo(expectedUsed));
            });

            return;
        }

        Assert.Fail(
            "Expected reset token was not found.");
    }

    protected sealed record IssuedResetToken(
        Guid Id,
        Guid AccountId,
        string RawToken,
        string TokenHash)
    {
        public override string ToString()
        {
            return "IssuedResetToken";
        }
    }
}
