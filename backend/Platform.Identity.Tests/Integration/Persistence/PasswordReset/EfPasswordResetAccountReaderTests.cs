using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class EfPasswordResetAccountReaderTests
    : IntegrationTestBase
{
    private const string TestPassword =
        "BeforeReset123!";

    [Test]
    public async Task FindActiveAccountIdAsync_ActiveAccount_ShouldReturnAccountId()
    {
        // Arrange
        string email =
            $"active-{Guid.NewGuid():N}@example.test";

        UserAccount account = await UserTestData.AddAsync(
            Factory,
            email,
            TestPassword);

        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act
        Guid result =
            await reader.FindActiveAccountIdAsync(email);

        // Assert
        Assert.That(result, Is.EqualTo(account.Id));
    }

    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task FindActiveAccountIdAsync_InactiveAccount_ShouldReturnEmptyId(
        AccountStatus status)
    {
        // Arrange
        string email =
            $"inactive-{Guid.NewGuid():N}@example.test";

        await UserTestData.AddAsync(
            Factory,
            email,
            TestPassword,
            status);

        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act
        Guid result =
            await reader.FindActiveAccountIdAsync(email);

        // Assert
        Assert.That(result, Is.EqualTo(Guid.Empty));
    }

    [Test]
    public async Task FindActiveAccountIdAsync_UnknownEmail_ShouldReturnEmptyId()
    {
        // Arrange
        string email =
            $"missing-{Guid.NewGuid():N}@example.test";

        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act
        Guid result =
            await reader.FindActiveAccountIdAsync(email);

        // Assert
        Assert.That(result, Is.EqualTo(Guid.Empty));
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("\t")]
    public async Task FindActiveAccountIdAsync_InvalidInput_ShouldReturnEmptyId(
        string email)
    {
        // Arrange
        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act
        Guid result =
            await reader.FindActiveAccountIdAsync(email);

        // Assert
        Assert.That(result, Is.EqualTo(Guid.Empty));
    }

    [Test]
    public async Task FindActiveAccountIdAsync_MultipleAccounts_ShouldReturnMatchingAccount()
    {
        // Arrange
        string firstEmail =
            $"first-{Guid.NewGuid():N}@example.test";

        string secondEmail =
            $"second-{Guid.NewGuid():N}@example.test";

        UserAccount first = await UserTestData.AddAsync(
            Factory,
            firstEmail,
            TestPassword);

        UserAccount second = await UserTestData.AddAsync(
            Factory,
            secondEmail,
            TestPassword);

        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act
        Guid result =
            await reader.FindActiveAccountIdAsync(secondEmail);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(second.Id));
            Assert.That(result, Is.Not.EqualTo(first.Id));
        });
    }

    [Test]
    public async Task FindActiveAccountIdAsync_PreCancelledRequest_ShouldPropagateCancellation()
    {
        // Arrange
        using CancellationTokenSource cancellation = new();

        cancellation.Cancel();

        IPasswordResetAccountReader reader =
            GetService<IPasswordResetAccountReader>();

        // Act & Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () =>
            {
                await reader.FindActiveAccountIdAsync(
                    "student@example.test",
                    cancellation.Token);
            });
    }
}
