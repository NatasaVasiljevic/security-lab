using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Persistence.PasswordReset;
using Platform.Identity.Services.PasswordReset;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetCompletionWorkflowTests
    : PasswordResetCompletionIntegrationTestBase
{
    [Test]
    public async Task Registration_CompletionService_ShouldBeScoped()
    {
        // Arrange
        await using AsyncServiceScope firstScope =
            Factory.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            Factory.Services.CreateAsyncScope();

        // Act
        IPasswordResetCompletionService first =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        IPasswordResetCompletionService repeated =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        IPasswordResetCompletionService second =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                first,
                Is.TypeOf<PasswordResetCompletionService>());

            Assert.That(
                repeated,
                Is.SameAs(first));

            Assert.That(
                second,
                Is.Not.SameAs(first));
        });
    }

    [Test]
    public async Task Registration_CompletionStore_ShouldBeScoped()
    {
        // Arrange
        await using AsyncServiceScope firstScope =
            Factory.Services.CreateAsyncScope();

        await using AsyncServiceScope secondScope =
            Factory.Services.CreateAsyncScope();

        // Act
        IPasswordResetCompletionStore first =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        IPasswordResetCompletionStore repeated =
            firstScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        IPasswordResetCompletionStore second =
            secondScope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                first,
                Is.TypeOf<EfPasswordResetCompletionStore>());

            Assert.That(
                repeated,
                Is.SameAs(first));

            Assert.That(
                second,
                Is.Not.SameAs(first));
        });
    }

    [Test]
    public async Task CompleteAsync_RealToken_ShouldCompleteResetAndRejectReplay()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionService firstService =
            GetService<IPasswordResetCompletionService>();

        IPasswordResetCompletionService secondService =
            GetService<IPasswordResetCompletionService>();

        // Act
        PasswordResetCompletionResult completed =
            await firstService.CompleteAsync(
                issued.RawToken,
                NewPassword);

        PasswordResetCompletionResult replay =
            await secondService.CompleteAsync(
                issued.RawToken,
                AnotherPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                completed.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Completed));

            Assert.That(
                completed.IsSuccessful,
                Is.True);

            Assert.That(
                replay.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Rejected));

            Assert.That(
                replay.IsSuccessful,
                Is.False);
        });

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }

    [Test]
    public async Task CompleteAsync_InvalidPasswordThenValidPassword_ShouldPreserveTokenUntilSuccess()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        IPasswordResetCompletionService service =
            GetService<IPasswordResetCompletionService>();

        // Act
        PasswordResetCompletionResult rejected =
            await service.CompleteAsync(
                issued.RawToken,
                "weak");

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                rejected.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.InvalidPassword));

            Assert.That(
                rejected.PasswordErrors,
                Is.Not.Empty);
        });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);

        // Act
        PasswordResetCompletionResult completed =
            await service.CompleteAsync(
                issued.RawToken,
                NewPassword);

        // Assert
        Assert.That(
            completed.Outcome,
            Is.EqualTo(
                PasswordResetCompletionOutcome.Completed));

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertTokenStateAsync(
            issued.Id,
            true);
    }
}
