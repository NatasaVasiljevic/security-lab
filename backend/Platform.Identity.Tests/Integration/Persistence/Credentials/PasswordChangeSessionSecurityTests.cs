using Microsoft.Extensions.DependencyInjection;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Persistence.Credentials;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeSessionSecurityTests
    : PasswordChangeIntegrationTestBase
{
    [Test]
    public async Task ChangePasswordForSessionAsync_ActiveSession_ShouldChangePassword()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        (string RawToken, Session Session) session =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                AuthLevel.Active);

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                session.Session.SessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(PasswordChangeOutcome.Success));

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            CurrentPassword);

        await AssertSessionRevocationAsync(
            session.Session.Id,
            true);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ChangePasswordForSessionAsync_InvalidSessionHandle_ShouldPreserveState(
        bool useEmptyHandle)
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid sessionId =
            await CreateSessionAsync(account.Id);

        Guid sessionHandle =
            useEmptyHandle
                ? Guid.Empty
                : Guid.NewGuid();

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                sessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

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
    public async Task ChangePasswordForSessionAsync_RevokedSession_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) revoked =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                AuthLevel.Active);

        Guid activeSessionId =
            await CreateSessionAsync(account.Id);

        await SessionTestData.RevokeAsync(
            revoked.Session.Id);

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                revoked.Session.SessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            activeSessionId,
            false);

        await AssertSessionRevocationAsync(
            revoked.Session.Id,
            true);
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_MfaPendingSession_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) pending =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                AuthLevel.MfaPending);

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                pending.Session.SessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            pending.Session.Id,
            false);
    }

    [Test]
    public async Task ChangePasswordForSessionAsync_OtherAccountSession_ShouldPreserveBothAccounts()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        UserAccount otherAccount =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        Guid ownSessionId =
            await CreateSessionAsync(account.Id);

        (string RawToken, Session Session) otherSession =
            await SessionTestData.CreateAsync(
                Factory,
                otherAccount.Id,
                AuthLevel.Active);

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                otherSession.Session.SessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertPasswordAsync(
            otherAccount.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            ownSessionId,
            false);

        await AssertSessionRevocationAsync(
            otherSession.Session.Id,
            false);
    }
    [Test]
    public async Task ChangePasswordForSessionAsync_ExpiredSession_ShouldPreserveState()
    {
        // Arrange
        UserAccount account =
            await CreateAccountAsync();

        Guid tokenId =
            await IssueTokenAsync(account.Id);

        (string RawToken, Session Session) expired =
            await SessionTestData.CreateAsync(
                Factory,
                account.Id,
                AuthLevel.Active,
                lifetime: TimeSpan.FromMinutes(-1));

        Guid activeSessionId =
            await CreateSessionAsync(account.Id);

        // Act
        PasswordChangeResult result =
            await ChangeForSessionAsync(
                account.Id,
                expired.Session.SessionHandle);

        // Assert
        Assert.That(
            result.Outcome,
            Is.EqualTo(
                PasswordChangeOutcome.NotAuthenticated));

        await AssertPasswordAsync(
            account.Id,
            CurrentPassword,
            NewPassword);

        await AssertUnusedTokenAsync(tokenId);

        await AssertSessionRevocationAsync(
            activeSessionId,
            false);
    }

    private async Task<PasswordChangeResult> ChangeForSessionAsync(
        Guid accountId,
        Guid sessionHandle)
    {
        await using AsyncServiceScope scope =
            Factory.Services.CreateAsyncScope();

        IPasswordChangeService service =
            scope.ServiceProvider.GetRequiredService<
                IPasswordChangeService>();

        return await service.ChangePasswordForSessionAsync(
            accountId,
            sessionHandle,
            CurrentPassword,
            NewPassword);
    }
}