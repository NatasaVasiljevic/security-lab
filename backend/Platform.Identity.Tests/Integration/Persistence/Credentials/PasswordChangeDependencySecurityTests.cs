using Microsoft.Extensions.DependencyInjection;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Persistence;
using Platform.Identity.Persistence.Credentials;
using Microsoft.Extensions.Options;
using Platform.Identity.Options.Sessions;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeDependencySecurityTests
    : PasswordChangeIntegrationTestBase
{
    [TestCase("")]
    [TestCase(" ")]
    [TestCase("oversized")]
    public async Task TryChangeForSessionAsync_InvalidGeneratedHash_ShouldPreserveAllState(
        string hashValue)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        string invalidHash =
            hashValue == "oversized"
                ? new string('A', 101)
                : hashValue;

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordPolicy policy =
            scope.ServiceProvider
                .GetRequiredService<IPasswordPolicy>();

        TimeProvider clock =
            scope.ServiceProvider
                .GetRequiredService<TimeProvider>();

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher
            .Setup(value => value.Verify(
                CurrentPassword,
                account.PasswordHash))
            .Returns(true);

        hasher
            .Setup(value =>
                value.Hash(NewPassword))
            .Returns(invalidHash);

        EfPasswordChangeStore store =
            new(
                db,
                hasher.Object,
                policy,
                clock,
                new OptionsWrapper<SessionOptions>(new SessionOptions()));

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(sessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Failed));

        hasher.Verify(
            value => value.Verify(
                CurrentPassword,
                account.PasswordHash),
            Times.Once());

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        hasher.VerifyNoOtherCalls();

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task TryChangeForSessionAsync_InvalidInitialTimestamp_ShouldPreserveState(
        bool useMaximumTimestamp)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        DateTimeOffset invalidTime =
            useMaximumTimestamp
                ? DateTimeOffset.MaxValue
                : default;

        Mock<TimeProvider> clock =
            new(MockBehavior.Strict);

        clock
            .Setup(value =>
                value.GetUtcNow())
            .Returns(invalidTime);

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordPolicy policy =
            scope.ServiceProvider
                .GetRequiredService<IPasswordPolicy>();

        EfPasswordChangeStore store =
            new(
                db,
                hasher.Object,
                policy,
                clock.Object,
                new OptionsWrapper<SessionOptions>(new SessionOptions()));

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(sessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Failed));

        hasher.VerifyNoOtherCalls();

        clock.Verify(
            value => value.GetUtcNow(),
            Times.Once());

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [Test]
    public async Task TryChangeForSessionAsync_ClockMovesBackwardsDuringHashing_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordPolicy policy =
            scope.ServiceProvider
                .GetRequiredService<IPasswordPolicy>();

        IPasswordHasher realHasher =
            scope.ServiceProvider
                .GetRequiredService<IPasswordHasher>();

        string newPasswordHash =
            realHasher.Hash(NewPassword);

        DateTimeOffset initialTime =
            scope.ServiceProvider.GetRequiredService<TimeProvider>()
                .GetUtcNow();

        Mock<TimeProvider> clock =
            new(MockBehavior.Strict);

        clock
            .SetupSequence(value =>
                value.GetUtcNow())
            .Returns(initialTime)
            .Returns(initialTime.AddSeconds(-1));

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher
            .Setup(value => value.Verify(
                CurrentPassword,
                account.PasswordHash))
            .Returns(true);

        hasher
            .Setup(value =>
                value.Hash(NewPassword))
            .Returns(newPasswordHash);

        EfPasswordChangeStore store =
            new(
                db,
                hasher.Object,
                policy,
                clock.Object,
                new OptionsWrapper<SessionOptions>(new SessionOptions()));

        // Act
        PasswordChangeOutcome outcome =
            await store.TryChangeForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(sessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Failed));

        clock.Verify(
            value => value.GetUtcNow(),
            Times.Exactly(2));

        hasher.Verify(
            value => value.Verify(
                CurrentPassword,
                account.PasswordHash),
            Times.Once());

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        hasher.VerifyNoOtherCalls();

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    [Test]
    public async Task TryChangeForSessionAsync_CancelledDuringPasswordHashing_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        using CancellationTokenSource cancellation =
            new();

        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        PlatformIdentityDbContext db =
            scope.ServiceProvider
                .GetRequiredService<
                    PlatformIdentityDbContext>();

        IPasswordPolicy policy =
            scope.ServiceProvider
                .GetRequiredService<IPasswordPolicy>();

        IPasswordHasher realHasher =
            scope.ServiceProvider
                .GetRequiredService<IPasswordHasher>();

        TimeProvider clock =
            scope.ServiceProvider
                .GetRequiredService<TimeProvider>();

        string newPasswordHash =
            realHasher.Hash(NewPassword);

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher
            .Setup(value => value.Verify(
                CurrentPassword,
                account.PasswordHash))
            .Returns(true);

        hasher
            .Setup(value =>
                value.Hash(NewPassword))
            .Returns(() =>
            {
                cancellation.Cancel();

                return newPasswordHash;
            });

        EfPasswordChangeStore store =
            new(
                db,
                hasher.Object,
                policy,
                clock,
                new OptionsWrapper<SessionOptions>(new SessionOptions()));

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await store.TryChangeForSessionAsync(
                    account.Id,
                    await GetSessionHandleAsync(sessionId),
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        Assert.That(
            cancellation.IsCancellationRequested,
            Is.True);

        hasher.Verify(
            value => value.Verify(
                CurrentPassword,
                account.PasswordHash),
            Times.Once());

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        hasher.VerifyNoOtherCalls();

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }
}
