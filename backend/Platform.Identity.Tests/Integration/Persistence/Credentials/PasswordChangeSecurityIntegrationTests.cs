using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Models.PasswordReset;
using Platform.Identity.Services.Credentials;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeSecurityIntegrationTests
    : PasswordChangeIntegrationTestBase
{
    [Test]
    public async Task TryChangeForSessionAsync_PreviouslyUsedResetToken_ShouldPreserveHistory()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid usedTokenId =
            await IssueTokenAsync(account.Id);

        if (await GetAsync<PasswordResetToken>(usedTokenId)
            is not PasswordResetToken issuedToken)
        {
            Assert.Fail("Expected reset token was not found.");
            return;
        }

        IPasswordResetCompletionStore resetStore =
            GetService<IPasswordResetCompletionStore>();

        bool resetCompleted =
            await resetStore.TryCompleteAsync(
                issuedToken.TokenHash,
                AnotherPassword);

        Assert.That(
            resetCompleted,
            Is.True);

        if (await GetAsync<PasswordResetToken>(usedTokenId)
            is not PasswordResetToken usedToken)
        {
            Assert.Fail("Expected used token was not found.");
            return;
        }

        Assert.That(
            usedToken.IsUsed,
            Is.True);

        DateTimeOffset originalUsedAt =
            usedToken.UsedAt;

        Guid unusedTokenId =
            await IssueTokenAsync(account.Id);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(
                account.Id,
                AnotherPassword,
                NewPassword);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        Assert.That(
            await GetAsync<PasswordResetToken>(
                unusedTokenId),
            Is.Null);

        if (await GetAsync<PasswordResetToken>(usedTokenId)
            is not PasswordResetToken persistedToken)
        {
            Assert.Fail("Used token history was deleted.");
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(
                persistedToken.IsUsed,
                Is.True);

            Assert.That(
                persistedToken.IsValid(),
                Is.True);

            Assert.That(
                persistedToken.UsedAt,
                Is.EqualTo(originalUsedAt));

            Assert.That(
                persistedToken.TokenHash,
                Is.EqualTo(usedToken.TokenHash));
        });

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            AnotherPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_PreviouslyRevokedSession_ShouldPreserveRevocationTimestamp()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid previousSessionId =
            await CreateSessionAsync(account.Id);

        PasswordChangeOutcome firstOutcome =
            await ChangeAsync(account.Id);

        Assert.That(
            firstOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        if (await GetAsync<Session>(previousSessionId)
            is not Session previousSession)
        {
            Assert.Fail("Expected session was not found.");
            return;
        }

        Assert.That(
            previousSession.RevokedAt.HasValue,
            Is.True);

        DateTimeOffset? previousRevocation =
            previousSession.RevokedAt;

        Guid newSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        // Act
        PasswordChangeOutcome secondOutcome =
            await ChangeAsync(
                account.Id,
                NewPassword,
                AnotherPassword);

        // Assert
        Assert.That(
            secondOutcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        if (await GetAsync<Session>(previousSessionId)
            is not Session persistedSession)
        {
            Assert.Fail("Expected session was not found.");
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(
                persistedSession.RevokedAt,
                Is.EqualTo(previousRevocation));

            Assert.That(
                persistedSession.LastActivityAt,
                Is.EqualTo(
                    previousSession.LastActivityAt));

            Assert.That(
                persistedSession.AuthLevel,
                Is.EqualTo(previousSession.AuthLevel));

            Assert.That(
                persistedSession.ExpiresAt,
                Is.EqualTo(previousSession.ExpiresAt));
        });

        await AssertSessionRevocationAsync(
            newSessionId,
            true);

        await AssertPasswordAsync(
            account.Id,
            AnotherPassword,
            NewPassword);
    }

    [Test]
    public async Task TryChangeForSessionAsync_ExistingLockout_ShouldPreserveLockoutState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        await UserTestData.LockAsync(
            Factory,
            account.Id,
            failedLogins: 3);

        if (await GetAsync<UserAccount>(account.Id)
            is not UserAccount before)
        {
            Assert.Fail("Expected account was not found.");
            return;
        }

        Assert.That(
            before.LockoutEnd.HasValue,
            Is.True);

        // Act
        PasswordChangeOutcome outcome =
            await ChangeAsync(account.Id);

        // Assert
        Assert.That(
            outcome,
            Is.EqualTo(
                PasswordChangeOutcome.Success));

        if (await GetAsync<UserAccount>(account.Id)
            is not UserAccount after)
        {
            Assert.Fail("Expected account was not found.");
            return;
        }

        Assert.Multiple(() =>
        {
            Assert.That(
                after.FailedLoginCount,
                Is.EqualTo(
                    before.FailedLoginCount));

            Assert.That(
                after.LockoutEnd,
                Is.EqualTo(
                    before.LockoutEnd));

            Assert.That(
                after.Status,
                Is.EqualTo(before.Status));

            Assert.That(
                after.Role,
                Is.EqualTo(before.Role));

            Assert.That(
                after.Email,
                Is.EqualTo(before.Email));
        });

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangePasswordForSessionAsync_DatabaseWriteFailure_ShouldRollbackAllChanges(
        bool failSessionUpdate)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid activeSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.Active);

        Guid pendingSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        Guid firstTokenId =
            await IssueTokenAsync(account.Id);

        Guid secondTokenId =
            await IssueTokenAsync(account.Id);

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value =>
                value.NonQueryExecutingAsync(
                    It.Is<DbCommand>(command =>
                        IsTargetCommand(
                            command,
                            failSessionUpdate)),
                    It.IsAny<CommandEventData>(),
                    It.IsAny<InterceptionResult<int>>(),
                    It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                Interlocked.Increment(
                    ref interceptedCommands);

                return ValueTask.FromException<
                    InterceptionResult<int>>(
                        new InvalidOperationException(
                            "Simulated database write failure."));
            });

        using Microsoft.AspNetCore.Mvc.Testing
            .WebApplicationFactory<Program> host =
                HostWithIdentityInterceptor(
                    interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        PasswordChangeService service =
            CreateService(scope.ServiceProvider);

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(activeSessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(
            firstTokenId);

        await AssertUnusedTokenAsync(
            secondTokenId);

        await AssertSessionRevocationAsync(
            activeSessionId,
            false);

        await AssertSessionRevocationAsync(
            pendingSessionId,
            false);
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_CancelledDuringSessionRevocation_ShouldRollbackAllChanges()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid activeSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.Active);

        Guid pendingSessionId =
            await CreateSessionAsync(
                account.Id,
                AuthLevel.MfaPending);

        using CancellationTokenSource cancellation =
            new();

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value =>
                value.NonQueryExecutingAsync(
                    It.Is<DbCommand>(command =>
                        IsTargetCommand(
                            command,
                            true)),
                    It.IsAny<CommandEventData>(),
                    It.IsAny<InterceptionResult<int>>(),
                    cancellation.Token))
            .Returns(() =>
            {
                Interlocked.Increment(
                    ref interceptedCommands);

                cancellation.Cancel();

                return ValueTask.FromCanceled<
                    InterceptionResult<int>>(
                        cancellation.Token);
            });

        using Microsoft.AspNetCore.Mvc.Testing
            .WebApplicationFactory<Program> host =
                HostWithIdentityInterceptor(
                    interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        PasswordChangeService service =
            CreateService(scope.ServiceProvider);

        // Act & Assert
        await Assert.ThrowsAsync(
            Is.InstanceOf<OperationCanceledException>(),
            async () =>
            {
                await service.ChangePasswordForSessionAsync(
                    account.Id,
                    await GetSessionHandleAsync(activeSessionId),
                    CurrentPassword,
                    NewPassword,
                    cancellation.Token);
            });

        Assert.Multiple(() =>
        {
            Assert.That(
                cancellation.IsCancellationRequested,
                Is.True);

            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            activeSessionId,
            false);

        await AssertSessionRevocationAsync(
            pendingSessionId,
            false);
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_PasswordUpdateAffectsZeroRows_ShouldRejectWithoutChangingState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        int interceptedCommands = 0;

        Mock<DbCommandInterceptor> interceptor =
            new()
            {
                CallBase = true
            };

        interceptor
            .Setup(value =>
                value.NonQueryExecutingAsync(
                    It.Is<DbCommand>(command =>
                        command.CommandText
                            .TrimStart()
                            .StartsWith(
                                "UPDATE",
                                StringComparison.OrdinalIgnoreCase) &&
                        command.CommandText.Contains(
                            "accounts",
                            StringComparison.OrdinalIgnoreCase) &&
                        command.CommandText.Contains(
                            "password_hash",
                            StringComparison.OrdinalIgnoreCase)),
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

        using Microsoft.AspNetCore.Mvc.Testing
            .WebApplicationFactory<Program> host =
                HostWithIdentityInterceptor(
                    interceptor.Object);

        await using AsyncServiceScope scope =
            host.Services.CreateAsyncScope();

        PasswordChangeService service =
            CreateService(scope.ServiceProvider);

        // Act
        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                account.Id,
                await GetSessionHandleAsync(sessionId),
                CurrentPassword,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                interceptedCommands,
                Is.EqualTo(1));

            Assert.That(
                result.Outcome,
                Is.EqualTo(
                    PasswordChangeOutcome.Failed));

            Assert.That(
                result.IsSuccessful,
                Is.False);
        });

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            sessionId,
            false);
    }

    private static bool IsTargetCommand(
        DbCommand command,
        bool targetSessionUpdate)
    {
        string sql =
            command.CommandText.TrimStart();

        if (targetSessionUpdate)
        {
            return sql.StartsWith(
                       "UPDATE",
                       StringComparison.OrdinalIgnoreCase) &&
                   sql.Contains(
                       "sessions",
                       StringComparison.OrdinalIgnoreCase) &&
                   sql.Contains(
                       "revoked_at",
                       StringComparison.OrdinalIgnoreCase);
        }

        return sql.StartsWith(
                   "DELETE",
                   StringComparison.OrdinalIgnoreCase) &&
               sql.Contains(
                   "password_reset_tokens",
                   StringComparison.OrdinalIgnoreCase);
    }
}
