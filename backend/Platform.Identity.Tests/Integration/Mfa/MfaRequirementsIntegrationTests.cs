using System.Net;
using System.Net.Http.Json;
using System.Web;
using Platform.Api.Contracts.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Helpers;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

/// <summary>
/// US-25 (IDN-06): the MFA requirements through HTTP, where the tests of US-17, US-18 and US-19 do not cover them:
/// a whole login, a write with a pending session, a retry after a wrong code, the enrollment code used again at
/// login, a privileged account without MFA and a second enrollment.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-06")]
[Category("US-25")]
public sealed class MfaRequirementsIntegrationTests : MfaIntegrationTestBase
{
    private const string MeUrl = "/api/auth/me";
    private const string VerifyUrl = "/api/auth/mfa/verify";
    private const string EnrollUrl = "/api/auth/mfa/enroll";

    // A protected admin route. The account does not exist, so a request that gets through changes nothing. Who may use
    // the route is decided by IDN-05 and not by MFA, so these tests check only whether the session is accepted (401).
    private static readonly string AdminUrl = $"/api/admin/accounts/{Guid.NewGuid()}/unlock";

    // Password, MFA code, Active.
    [Test]
    public async Task Login_PasswordThenValidCode_ShouldReturnActiveSession()
    {
        // Arrange
        const string email = "us25-full-login@platform.com";
        var secret = TotpHelpers.GenerateSecret();
        var user = await UserTestData.AddAsync(Factory, email, Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, secret);

        // Act
        var login = await LoginAsync(email);
        SetSessionCookie(login);
        var meBeforeCode = await Client.GetAsync(MeUrl);
        var verify = await VerifyAsync(MfaTestData.CurrentCode(secret));
        SetSessionCookie(verify);
        var meAfterCode = await Client.GetAsync(MeUrl);

        // Assert
        var loginBody = await login.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.That(loginBody!.MfaRequired, Is.True);
        Assert.That(loginBody.MfaEnrollmentRequired, Is.False, "the account already has MFA");
        Assert.That(meBeforeCode.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(meAfterCode.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var me = await meAfterCode.Content.ReadFromJsonAsync<MeResponse>();
        Assert.That(me, Is.EqualTo(new MeResponse(user.Id, nameof(AuthLevel.Active))));
    }

    // A pending session must not change anything either. The target is a session of the same account, so the
    // refusal comes from the level of the calling session and not from ownership.
    [Test]
    public async Task RevokeSession_MfaPendingSession_ShouldReturn401_AndKeepTheTargetSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "us25-pending-write@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var target = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        var caller = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(caller.RawToken);

        // Act
        var response = await Client.DeleteAsync($"/api/auth/sessions/{target.Session.SessionHandle}");

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await SessionTestData.GetAsync(Factory, target.Session.Id))!.RevokedAt, Is.Null);
    }

    // Positive control of the test above: the same request with an Active session revokes the target.
    [Test]
    public async Task RevokeSession_ActiveSession_ShouldReturn204_AndRevokeTheTargetSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "us25-active-write@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var target = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        var caller = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        SetSessionCookie(caller.RawToken);

        // Act
        var response = await Client.DeleteAsync($"/api/auth/sessions/{target.Session.SessionHandle}");

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That((await SessionTestData.GetAsync(Factory, target.Session.Id))!.RevokedAt, Is.Not.Null);
    }

    [Test]
    public async Task Verify_WrongCodeThenValidCode_ShouldKeepTheSessionPending_ThenReturnActiveSession()
    {
        // Arrange
        const string email = "us25-wrong-then-valid@platform.com";
        var secret = TotpHelpers.GenerateSecret();
        var user = await UserTestData.AddAsync(Factory, email, Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, secret);
        await LoginExistingAsync(email);

        // Act
        var wrong = await VerifyAsync(MfaTestData.WrongCode(secret));
        var sessionAfterWrongCode = await GetCurrentSessionAsync();
        var valid = await VerifyAsync(MfaTestData.CurrentCode(secret));
        SetSessionCookie(valid);
        var me = await Client.GetAsync(MeUrl);

        // Assert
        Assert.That(wrong.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(sessionAfterWrongCode!.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        Assert.That(sessionAfterWrongCode.RevokedAt, Is.Null);
        Assert.That(valid.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // Replay across two steps: the code that confirmed the enrollment is used up, although it is still in its
    // time window. The next code then works, so the refusal is about the used code and not about the account.
    [Test]
    public async Task Verify_CodeThatConfirmedTheEnrollment_ShouldReturn401_AndAcceptTheNextCode()
    {
        // Arrange
        const string email = "us25-enrollment-code-replay@platform.com";
        await LoginAsAsync(email);
        var secret = await EnrollAndReadSecretAsync();
        var code = MfaTestData.CurrentCode(secret);
        var confirm = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = code });
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        ClearSessionCookie();
        await LoginExistingAsync(email);

        // Act
        var replayed = await VerifyAsync(code);
        var sessionAfterReplay = await GetCurrentSessionAsync();
        var next = await VerifyAsync(MfaTestData.NextCode(secret));

        // Assert
        Assert.That(replayed.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(sessionAfterReplay!.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        Assert.That(next.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // US-19: the confirmation enables MFA, but it is not the second factor of the login. Full access comes only
    // after verify.
    [Test]
    [Category("US-19")]
    public async Task Login_AdministratorWithoutMfa_ShouldGetAccessOnlyAfterEnrollmentAndVerification()
    {
        // Arrange
        const string email = "us25-admin-without-mfa@platform.com";
        var admin = await UserTestData.AddAsync(Factory, email, Password, role: AccountRole.Administrator);

        // Act & Assert: each step of the flow is checked before the next one.
        var login = await LoginAsync(email);
        var loginBody = await login.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.That(loginBody, Is.EqualTo(new LoginResponse(admin.Id, true, true)));
        SetSessionCookie(login);
        await AssertNoAccessAsync("after the password");

        var secret = await EnrollRequiredAndReadSecretAsync();
        await AssertNoAccessAsync("after the enrollment started");

        var confirm = await Client.PostAsJsonAsync(
            "/api/auth/mfa/enroll/required/confirm", new { Code = MfaTestData.CurrentCode(secret) });
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await GetCredentialsAsync(admin.Id))!.MfaEnabled, Is.True);
        await AssertNoAccessAsync("after the enrollment was confirmed");

        var verify = await VerifyAsync(MfaTestData.NextCode(secret));
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        SetSessionCookie(verify);
        var me = await Client.GetFromJsonAsync<MeResponse>(MeUrl);
        Assert.That(me, Is.EqualTo(new MeResponse(admin.Id, nameof(AuthLevel.Active))));
        Assert.That((await Client.PostAsync(AdminUrl, null)).StatusCode, Is.Not.EqualTo(HttpStatusCode.Unauthorized));
    }

    // US-19: the enrollment that a role requires has its own route. The ordinary one needs an Active session, so a
    // pending session of a privileged account gets nothing from it. The password is in the body because the
    // refusal must come from the session level and not from a missing password (step-up, US-31).
    [TestCase(AccountRole.Administrator)]
    [TestCase(AccountRole.Teacher)]
    [Category("US-19")]
    public async Task Enroll_PrivilegedAccountWithoutMfa_ShouldReturn401_AndStoreNoEnrollment(AccountRole role)
    {
        // Arrange
        const string email = "us25-privileged-enroll@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password, role: role);
        await LoginExistingAsync(email);

        // Act
        var response = await Client.PostAsJsonAsync(EnrollUrl, new { Password });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await GetCredentialsAsync(user.Id), Is.Null);
    }

    // US-19: verify without MFA cannot turn the pending session of a privileged account into an Active one. The
    // started enrollment has a valid code, but it is not confirmed.
    [TestCase(AccountRole.Administrator)]
    [TestCase(AccountRole.Teacher)]
    [Category("US-19")]
    public async Task Verify_PrivilegedAccountWithUnconfirmedEnrollment_ShouldReturn401_AndKeepTheSessionPending(
        AccountRole role)
    {
        // Arrange
        const string email = "us25-privileged-verify@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password, role: role);
        await LoginExistingAsync(email);
        var secret = await EnrollRequiredAndReadSecretAsync();

        // Act
        var response = await VerifyAsync(MfaTestData.CurrentCode(secret));

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await GetCurrentSessionAsync())!.AuthLevel, Is.EqualTo(AuthLevel.MfaPending));
        var sessions = await SessionTestData.GetForUserAsync(Factory, user.Id);
        Assert.That(sessions.Select(session => session.AuthLevel), Has.None.EqualTo(AuthLevel.Active));
    }

    // A second enrollment must not replace the authenticator: the stored secret stays the same and its codes still
    // complete a login.
    [Test]
    public async Task Enroll_MfaAlreadyEnabled_ShouldReturn409_AndKeepTheOldAuthenticatorWorking()
    {
        // Arrange
        const string email = "us25-second-enrollment@platform.com";
        var secret = TotpHelpers.GenerateSecret();
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var before = await MfaTestData.AddEnabledAsync(Factory, user.Id, secret);
        await LoginExistingAsync(email);
        var firstLogin = await VerifyAsync(MfaTestData.CurrentCode(secret));
        Assert.That(firstLogin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        SetSessionCookie(firstLogin);

        // Act
        var enroll = await Client.PostAsJsonAsync(EnrollUrl, new { Password });
        var stored = (await GetCredentialsAsync(user.Id))!;
        ClearSessionCookie();
        await LoginExistingAsync(email);
        var secondLogin = await VerifyAsync(MfaTestData.NextCode(secret));

        // Assert
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await enroll.Content.ReadAsStringAsync(),
            Does.Contain("mfa_already_enabled").And.Not.Contain("otpauth://"));
        Assert.That(stored.MfaEnabled, Is.True);
        Assert.That(stored.TotpSecretCiphertext, Is.EqualTo(before.TotpSecretCiphertext));
        Assert.That(stored.PendingTotpSecretCiphertext, Is.Null);
        Assert.That(secondLogin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    private static async Task<HttpResponseMessage> VerifyAsync(string code) =>
        await Client.PostAsJsonAsync(VerifyUrl, new { Code = code });

    /// <summary>Starts the enrollment that the role requires and returns the secret from the returned URI.</summary>
    private static async Task<string> EnrollRequiredAndReadSecretAsync()
    {
        var response = await Client.PostAsync("/api/auth/mfa/enroll/required", null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        return HttpUtility.ParseQueryString(new Uri(body!.Uri).Query)["secret"]!;
    }

    private static async Task AssertNoAccessAsync(string step)
    {
        Assert.That((await Client.GetAsync(MeUrl)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), step);
        Assert.That((await Client.PostAsync(AdminUrl, null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), step);
    }
}
