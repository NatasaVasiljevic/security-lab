using System.Net;
using Platform.Identity.Enums;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Entities;
using Platform.Identity.Interfaces.Credentials;
using Platform.Identity.Models.Credentials;

namespace Platform.Identity.Tests.Integration.Login;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordChangeLoginConcurrencyIntegrationTests
    : StaleCredentialIntegrationTestBase
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_PasswordChangedAfterVerification_ShouldRejectLoginAndCreateNoSession(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        Guid initiatingSessionId = Guid.Empty;

        // Act
        LoginObservation observation =
            await LoginDuringCredentialChangeAsync(
                account,
                async cancellationToken =>
                {
                    initiatingSessionId = await ChangePasswordAsync(
                        account.Id,
                        cancellationToken);
                });

        // Assert
        List<Session> sessions =
            await SessionTestData.GetForUserAsync(Factory, account.Id);

        Assert.Multiple(() =>
        {
            Assert.That(observation.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(observation.SessionCookieIssued, Is.False);
            Assert.That(sessions.Select(session => session.Id),
                Is.EqualTo(new[] { initiatingSessionId }));
            Assert.That(sessions.All(session => session.RevokedAt.HasValue), Is.True);
        });
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ChangePassword_LoginCompletedBeforeChange_ShouldRevokeExistingSession(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        LoginObservation login =
            await LoginAsync(
                account.Email,
                OldPassword);

        await AssertSuccessfulLoginAsync(
            account.Id,
            login,
            mfaEnabled);

        // Act
        await ChangePasswordAsync(
            account.Id,
            CancellationToken.None);

        // Assert
        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertAllSessionsRevokedAsync(
            account.Id);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_PasswordChangedSuccessfully_ShouldAcceptNewPasswordAndPreserveOtherAccount(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        UserAccount otherAccount =
            await CreateLoginAccountAsync(
                false);

        LoginObservation otherLogin =
            await LoginAsync(
                otherAccount.Email,
                OldPassword);

        await AssertSuccessfulLoginAsync(
            otherAccount.Id,
            otherLogin,
            false);

        await ChangePasswordAsync(
            account.Id,
            CancellationToken.None);

        // Act
        LoginObservation oldPasswordLogin =
            await LoginAsync(
                account.Email,
                OldPassword);

        LoginObservation newPasswordLogin =
            await LoginAsync(
                account.Email,
                NewPassword);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                oldPasswordLogin.StatusCode,
                Is.EqualTo(
                    System.Net.HttpStatusCode.Unauthorized));

            Assert.That(
                oldPasswordLogin.SessionCookieIssued,
                Is.False);
        });

        await AssertSuccessfulLoginAsync(
            account.Id,
            newPasswordLogin,
            mfaEnabled);

        await AssertSuccessfulLoginAsync(
            otherAccount.Id,
            otherLogin,
            false);

        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertPasswordAsync(
            otherAccount.Id,
            OldPassword,
            NewPassword);
    }

    private static async Task<Guid> ChangePasswordAsync(
        Guid accountId,
        CancellationToken cancellationToken)
    {
        (string RawToken, Session Session) initiating =
            await SessionTestData.CreateAsync(
                Factory,
                accountId,
                AuthLevel.Active,
                ct: cancellationToken);

        IPasswordChangeService service =
            GetService<IPasswordChangeService>();

        PasswordChangeResult result =
            await service.ChangePasswordForSessionAsync(
                accountId,
                initiating.Session.SessionHandle,
                OldPassword,
                NewPassword,
                cancellationToken);

        Assert.That(
            result.IsSuccessful,
            Is.True,
            "The password change must commit successfully.");

        return initiating.Session.Id;
    }
}
