using System.Data.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums.PasswordReset;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.PasswordReset;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetCompletionTransactionTests
    : PasswordResetCompletionIntegrationTestBase
{
    [Test]
    public async Task CompleteAsync_SessionUpdateFailure_ShouldRollbackAllChanges()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken first =
            await IssueTokenAsync(account.Id);

        IssuedResetToken second =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value => value.NonQueryExecutingAsync(
                It.Is<DbCommand>(command =>
                    IsSessionRevocationCommand(command)),
                It.IsAny<CommandEventData>(),
                It.IsAny<InterceptionResult<int>>(),
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(
                    ref interceptedCommands);

                return ValueTask.FromException<InterceptionResult<int>>(
                    new InvalidOperationException(
                        "Simulated session update failure."));
            });

        using WebApplicationFactory<Program> host =
            HostWithIdentityInterceptor(
                interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionService service =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                first.RawToken,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Unavailable));

            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));
        });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            first.Id,
            false);

        await AssertTokenStateAsync(
            second.Id,
            false);

        Assert.That(
            await GetAsync<Session>(session.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Null);
    }

    [Test]
    public async Task CompleteAsync_CancellationBeforeSessionUpdate_ShouldRollbackAllChanges()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken first =
            await IssueTokenAsync(account.Id);

        IssuedResetToken second =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id);

        using CancellationTokenSource cancellation =
            new();

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value => value.NonQueryExecutingAsync(
                It.Is<DbCommand>(command =>
                    IsSessionRevocationCommand(command)),
                It.IsAny<CommandEventData>(),
                It.IsAny<InterceptionResult<int>>(),
                cancellation.Token))
            .Returns(() =>
            {
                Interlocked.Increment(
                    ref interceptedCommands);

                cancellation.Cancel();

                return ValueTask.FromCanceled<InterceptionResult<int>>(
                    cancellation.Token);
            });

        using WebApplicationFactory<Program> host =
            HostWithIdentityInterceptor(
                interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionService service =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.CompleteAsync(
                    first.RawToken,
                    NewPassword,
                    cancellation.Token);
            });

        Assert.Multiple(() =>
        {
            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));

            Assert.That(
                cancellation.IsCancellationRequested,
                Is.True);
        });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            first.Id,
            false);

        await AssertTokenStateAsync(
            second.Id,
            false);

        Assert.That(
            await GetAsync<Session>(session.Session.Id),
            Has.Property(nameof(Session.RevokedAt))
                .Null);
    }

    [Test]
    public async Task CompleteAsync_PasswordUpdateAffectsNoRows_ShouldRollbackTokenConsumption()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value => value.NonQueryExecutingAsync(
                It.Is<DbCommand>(command =>
                    IsPasswordUpdateCommand(command)),
                It.IsAny<CommandEventData>(),
                It.IsAny<InterceptionResult<int>>(),
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(
                    ref interceptedCommands);

                return ValueTask.FromResult(
                    InterceptionResult<int>
                        .SuppressWithResult(0));
            });

        using WebApplicationFactory<Program> host =
            HostWithIdentityInterceptor(
                interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionService service =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionService>();

        // Act
        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                issued.RawToken,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordResetCompletionOutcome.Rejected));

            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));
        });

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task TryCompleteAsync_TokenExpiresDuringHashing_ShouldPreserveDatabaseState(
        int secondsAfterExpiry)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        DateTimeOffset initialTime =
            new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        DateTimeOffset expiresAt =
            initialTime.AddMinutes(1);

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                account.Id,
                new string('A', 64),
                initialTime.AddMinutes(-1),
                expiresAt);

        await InsertAsync(token);

        DateTimeOffset currentTime =
            initialTime;

        Mock<TimeProvider> clock =
            new();

        clock.Setup(value => value.GetUtcNow())
            .Returns(() => currentTime);

        IPasswordHasher realHasher =
            GetService<IPasswordHasher>();

        string passwordHash =
            realHasher.Hash(NewPassword);

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher.Setup(value => value.Hash(NewPassword))
            .Returns(() =>
            {
                currentTime =
                    expiresAt.AddSeconds(
                        secondsAfterExpiry);

                return passwordHash;
            });

        using WebApplicationFactory<Program> host =
            HostWithHasherAndClock(
                hasher.Object,
                clock.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                token.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            token.Id,
            false);
    }

    [Test]
    public async Task TryCompleteAsync_ClockMovesBackwardsDuringHashing_ShouldRejectReset()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        DateTimeOffset initialTime =
            new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

        PasswordResetToken token =
            PasswordResetTokenTestData.Create(
                account.Id,
                new string('B', 64),
                initialTime.AddMinutes(-1),
                initialTime.AddMinutes(30));

        await InsertAsync(token);

        DateTimeOffset currentTime =
            initialTime;

        Mock<TimeProvider> clock =
            new();

        clock.Setup(value => value.GetUtcNow())
            .Returns(() => currentTime);

        IPasswordHasher realHasher =
            GetService<IPasswordHasher>();

        string passwordHash =
            realHasher.Hash(NewPassword);

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher.Setup(value => value.Hash(NewPassword))
            .Returns(() =>
            {
                currentTime =
                    initialTime.AddSeconds(-1);

                return passwordHash;
            });

        using WebApplicationFactory<Program> host =
            HostWithHasherAndClock(
                hasher.Object,
                clock.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                token.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            token.Id,
            false);
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("oversized")]
    public async Task TryCompleteAsync_InvalidPasswordHash_ShouldPreserveDatabaseState(
        string hashValue)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        IssuedResetToken issued =
            await IssueTokenAsync(account.Id);

        string invalidHash =
            hashValue == "oversized"
                ? new string('X', 101)
                : hashValue;

        Mock<IPasswordHasher> hasher =
            new(MockBehavior.Strict);

        hasher.Setup(value => value.Hash(NewPassword))
            .Returns(invalidHash);

        TimeProvider clock =
            GetService<TimeProvider>();

        using WebApplicationFactory<Program> host =
            HostWithHasherAndClock(
                hasher.Object,
                clock);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        IPasswordResetCompletionStore store =
            scope.ServiceProvider
                .GetRequiredService<IPasswordResetCompletionStore>();

        // Act
        bool completed =
            await store.TryCompleteAsync(
                issued.TokenHash,
                NewPassword);

        // Assert
        Assert.That(completed, Is.False);

        hasher.Verify(
            value => value.Hash(NewPassword),
            Times.Once());

        await AssertPasswordAsync(
            account.Id,
            OldPassword,
            NewPassword);

        await AssertTokenStateAsync(
            issued.Id,
            false);
    }

    private static bool IsSessionRevocationCommand(
        DbCommand command)
    {
        return command.CommandText
                   .TrimStart()
                   .StartsWith(
                       "UPDATE",
                       StringComparison.OrdinalIgnoreCase) &&
               command.CommandText.Contains(
                   "sessions",
                   StringComparison.OrdinalIgnoreCase) &&
               command.CommandText.Contains(
                   "revoked_at",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPasswordUpdateCommand(
        DbCommand command)
    {
        return command.CommandText
                   .TrimStart()
                   .StartsWith(
                       "UPDATE",
                       StringComparison.OrdinalIgnoreCase) &&
               command.CommandText.Contains(
                   "accounts",
                   StringComparison.OrdinalIgnoreCase) &&
               command.CommandText.Contains(
                   "password_hash",
                   StringComparison.OrdinalIgnoreCase);
    }

    private static WebApplicationFactory<Program>
        HostWithHasherAndClock(
            IPasswordHasher hasher,
            TimeProvider clock)
    {
        return Factory.WithWebHostBuilder(
            builder => builder.ConfigureTestServices(
                services =>
                {
                    services.RemoveAll<IPasswordHasher>();

                    services.AddSingleton(hasher);

                    services.RemoveAll<TimeProvider>();

                    services.AddSingleton(clock);
                }));
    }
}
