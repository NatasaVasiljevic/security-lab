using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class EfPasswordResetRecipientReaderTests
    : IntegrationTestBase
{
    private const string TestPassword =
        "BeforeReset123!";

    [Test]
    public async Task FindActiveRecipientAsync_ActiveAccount_ShouldReturnRecipient()
    {
        // Arrange
        UserAccount account = await UserTestData.AddAsync(
            Factory,
            $"reset-active-{Guid.NewGuid():N}@example.test",
            TestPassword);

        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(account.Id);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Exists, Is.True);

            Assert.That(
                result.AccountId,
                Is.EqualTo(account.Id));

            Assert.That(
                result.Email,
                Is.EqualTo(account.Email));
        });
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task FindActiveRecipientAsync_InactiveAccount_ShouldReturnUnavailable(
        AccountStatus status)
    {
        // Arrange
        UserAccount account = await UserTestData.AddAsync(
            Factory,
            $"reset-inactive-{Guid.NewGuid():N}@example.test",
            TestPassword,
            status: status);

        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(account.Id);

        // Assert
        AssertUnavailable(result);
    }

    [Test]
    public async Task FindActiveRecipientAsync_UnknownAccount_ShouldReturnUnavailable()
    {
        // Arrange
        Guid accountId = Guid.NewGuid();

        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(accountId);

        // Assert
        AssertUnavailable(result);
    }

    [Test]
    public async Task FindActiveRecipientAsync_EmptyAccountId_ShouldReturnUnavailable()
    {
        // Arrange
        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(Guid.Empty);

        // Assert
        AssertUnavailable(result);
    }

    [Test]
    public async Task FindActiveRecipientAsync_MultipleActiveAccounts_ShouldReturnOnlyRequestedRecipient()
    {
        // Arrange
        UserAccount requestedAccount =
            await UserTestData.AddAsync(
                Factory,
                $"reset-requested-{Guid.NewGuid():N}@example.test",
                TestPassword);

        UserAccount otherAccount =
            await UserTestData.AddAsync(
                Factory,
                $"reset-other-{Guid.NewGuid():N}@example.test",
                TestPassword);

        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(
                requestedAccount.Id);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Exists, Is.True);

            Assert.That(
                result.AccountId,
                Is.EqualTo(requestedAccount.Id));

            Assert.That(
                result.Email,
                Is.EqualTo(requestedAccount.Email));

            Assert.That(
                result.AccountId,
                Is.Not.EqualTo(otherAccount.Id));

            Assert.That(
                result.Email,
                Is.Not.EqualTo(otherAccount.Email));
        });
    }

    [Test]
    public async Task FindActiveRecipientAsync_UnknownAccountWithExistingAccounts_ShouldReturnUnavailable()
    {
        // Arrange
        await UserTestData.AddAsync(
            Factory,
            $"reset-existing-{Guid.NewGuid():N}@example.test",
            TestPassword);

        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        // Act
        PasswordResetRecipient result =
            await reader.FindActiveRecipientAsync(
                Guid.NewGuid());

        // Assert
        AssertUnavailable(result);
    }

    [Test]
    public async Task FindActiveRecipientAsync_PreCancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        IPasswordResetRecipientReader reader =
            GetService<IPasswordResetRecipientReader>();

        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await reader.FindActiveRecipientAsync(
                    Guid.NewGuid(),
                    cancellation.Token);
            });
    }

    private static void AssertUnavailable(
        PasswordResetRecipient result)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.Exists, Is.False);

            Assert.That(
                result.AccountId,
                Is.EqualTo(Guid.Empty));

            Assert.That(result.Email, Is.Empty);
        });
    }
}
