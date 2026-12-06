using Platform.Identity.Entities;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Tests.Integration.Login;

[TestFixture]
[NonParallelizable]
[Category("IDN-04")]
public sealed class PasswordResetLoginConcurrencyIntegrationTests
    : StaleCredentialIntegrationTestBase
{
    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_PasswordResetAfterVerification_ShouldRejectLoginAndCreateNoSession(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        IssuedResetToken token =
            await IssueTokenAsync(
                account.Id);

        // Act
        LoginObservation observation =
            await LoginDuringCredentialChangeAsync(
                account,
                cancellationToken =>
                    ResetPasswordAsync(
                        token,
                        cancellationToken));

        // Assert
        await AssertTokenStateAsync(
            token.Id,
            true);

        await AssertRejectedLoginAsync(
            account.Id,
            observation);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task ResetPassword_LoginCompletedBeforeReset_ShouldRevokeExistingSession(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        IssuedResetToken token =
            await IssueTokenAsync(
                account.Id);

        LoginObservation login =
            await LoginAsync(
                account.Email,
                OldPassword);

        await AssertSuccessfulLoginAsync(
            account.Id,
            login,
            mfaEnabled);

        // Act
        await ResetPasswordAsync(
            token,
            CancellationToken.None);

        // Assert
        await AssertPasswordAsync(
            account.Id,
            NewPassword,
            OldPassword);

        await AssertTokenStateAsync(
            token.Id,
            true);

        await AssertAllSessionsRevokedAsync(
            account.Id);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Login_PasswordResetSuccessfully_ShouldAcceptNewPasswordAndPreserveOtherAccount(
        bool mfaEnabled)
    {
        // Arrange
        UserAccount account =
            await CreateLoginAccountAsync(
                mfaEnabled);

        UserAccount otherAccount =
            await CreateLoginAccountAsync(
                false);

        IssuedResetToken token =
            await IssueTokenAsync(
                account.Id);

        IssuedResetToken otherToken =
            await IssueTokenAsync(
                otherAccount.Id);

        LoginObservation otherLogin =
            await LoginAsync(
                otherAccount.Email,
                OldPassword);

        await AssertSuccessfulLoginAsync(
            otherAccount.Id,
            otherLogin,
            false);

        await ResetPasswordAsync(
            token,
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

        await AssertTokenStateAsync(
            token.Id,
            true);

        await AssertTokenStateAsync(
            otherToken.Id,
            false);
    }

    private static async Task ResetPasswordAsync(
        IssuedResetToken token,
        CancellationToken cancellationToken)
    {
        IPasswordResetCompletionService service =
            GetService<IPasswordResetCompletionService>();

        PasswordResetCompletionResult result =
            await service.CompleteAsync(
                token.RawToken,
                NewPassword,
                cancellationToken);

        Assert.That(
            result.IsSuccessful,
            Is.True,
            "The password reset must commit successfully.");
    }
}