using System.Net;
using System.Net.Http.Json;
using System.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Net.Http.Headers;
using Moq;
using Platform.Api.Contracts.Identity;
using Platform.Api.Modules.SessionSecurity.Rotation;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;
using Platform.SessionSecurity.Contracts;
using Platform.SessionSecurity.Domain;

// IDN-11 TIM 09
namespace Platform.Identity.Tests.Integration.Login;

/// <summary>
/// IDN-11 against the real host and PostgreSQL: a cookie from before a login (D7) or a privilege
/// change is rejected everywhere, including after logout and account blocking, and the audited
/// rotation never carries a token or a session handle (AUD-03). Cookies are sent explicitly per
/// request, so no cookie jar can hide a stale or a planted cookie.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-11")]
public class SessionFixationIntegrationTests : IntegrationTestBase
{
    private const string Password = "Password123!";
    private const string LoginUrl = "/api/auth/login";
    private const string MeUrl = "/api/auth/me";
    private const string MfaEnrollUrl = "/api/auth/mfa/enroll";
    private const string MfaEnrollConfirmUrl = "/api/auth/mfa/enroll/confirm";

    // Set in OneTimeSetUp before any test runs.
    private static HttpClient _http = null!;
    private static WebApplicationFactory<Program> _audited = null!;
    private static HttpClient _auditedHttp = null!;
    private static WebApplicationFactory<Program> _failingAudit = null!;
    private static HttpClient _failingAuditHttp = null!;

    [OneTimeSetUp]
    public void CreateClients()
    {
        _http = NoCookieClient(Factory);
        _audited = HostWithRealAudit();
        _auditedHttp = NoCookieClient(_audited);
        _failingAudit = HostWithFailingRotationAudit();
        _failingAuditHttp = NoCookieClient(_failingAudit);
    }

    [OneTimeTearDown]
    public async Task DisposeClients()
    {
        _http.Dispose();
        _auditedHttp.Dispose();
        _failingAuditHttp.Dispose();
        await _audited.DisposeAsync();
        await _failingAudit.DisposeAsync();
    }

    [Test]
    public async Task Login_WithPlantedCookieOfAnotherAccount_ShouldRejectThePlantedCookie_AndAcceptTheNewOne()
    {
        // Arrange: the attacker logs in and plants a valid cookie of their own session in the victim's browser.
        var attacker = await UserTestData.AddAsync(Factory, "attacker-a@example.com", Password);
        var plantedToken = SessionCookieValue(await LoginAsync(_http, attacker.Email, cookie: null));
        var victim = await UserTestData.AddAsync(Factory, "victim-a@example.com", Password);

        // Act
        var login = await LoginAsync(_http, victim.Email, plantedToken);
        var victimToken = SessionCookieValue(login);
        var plantedAfterLogin = await SendAsync(HttpMethod.Get, MeUrl, plantedToken);
        var victimAfterLogin = await SendAsync(HttpMethod.Get, MeUrl, victimToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(victimToken, Is.Not.EqualTo(plantedToken));
            Assert.That(plantedAfterLogin.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(victimAfterLogin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Login_WithCookieOfAnEarlierLogin_ShouldRejectThePreviousCookie_AndAcceptTheNewOne()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-b@example.com", Password);
        var firstToken = SessionCookieValue(await LoginAsync(_http, user.Email, cookie: null));

        // Act
        var secondToken = SessionCookieValue(await LoginAsync(_http, user.Email, firstToken));
        var firstAfterLogin = await SendAsync(HttpMethod.Get, MeUrl, firstToken);
        var secondAfterLogin = await SendAsync(HttpMethod.Get, MeUrl, secondToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(secondToken, Is.Not.EqualTo(firstToken));
            Assert.That(firstAfterLogin.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(secondAfterLogin.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task LoginWithMfa_WithPlantedCookie_ShouldRejectThePlantedAndPendingCookies_AndAcceptTheActiveOne()
    {
        // Arrange: the victim has MFA enabled, so the login gives an MfaPending session that
        // POST /api/auth/mfa/verify replaces with an Active one.
        var attacker = await UserTestData.AddAsync(Factory, "attacker-k@example.com", Password);
        var plantedToken = SessionCookieValue(await LoginAsync(_http, attacker.Email, cookie: null));
        var victim = await UserTestData.AddAsync(Factory, "victim-k@example.com", Password);
        var secret = TotpHelpers.GenerateSecret();
        await MfaTestData.AddEnabledAsync(Factory, victim.Id, secret);

        // Act
        var login = await LoginAsync(_http, victim.Email, plantedToken);
        var pendingToken = SessionCookieValue(login);
        var verify = await SendAsync(
            HttpMethod.Post, "/api/auth/mfa/verify", pendingToken, new { Code = MfaTestData.CurrentCode(secret) });
        var activeToken = SessionCookieValue(verify);
        var plantedAfterVerify = await SendAsync(HttpMethod.Get, MeUrl, plantedToken);
        var pendingAfterVerify = await SendAsync(HttpMethod.Get, MeUrl, pendingToken);
        var activeAfterVerify = await SendAsync(HttpMethod.Get, MeUrl, activeToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(activeToken, Is.Not.Null.And.Not.EqualTo(pendingToken).And.Not.EqualTo(plantedToken));
            Assert.That(plantedAfterVerify.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(pendingAfterVerify.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(activeAfterVerify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Login_WithPlantedCookie_ShouldAuditTheRotationOfTheAccountThatLoggedIn_WithoutTokenOrHandle()
    {
        // Arrange
        var attacker = await UserTestData.AddAsync(Factory, "attacker-c@example.com", Password);
        var plantedToken = SessionCookieValue(await LoginAsync(_auditedHttp, attacker.Email, cookie: null));
        var plantedSession = (await SessionTestData.GetForUserAsync(Factory, attacker.Id)).Single();
        var victim = await UserTestData.AddAsync(Factory, "victim-c@example.com", Password);

        // Act
        var victimToken = SessionCookieValue(await LoginAsync(_auditedHttp, victim.Email, plantedToken));
        var records = await AuditTestData.RowsAsync(victim.Id, AuditEventTypes.SessionRotated);

        // Assert
        var record = records.Single();
        Assert.Multiple(() =>
        {
            Assert.That(record.Raw, Does.Contain("login"));
            Assert.That(record.Raw, Does.Not.Contain(plantedToken));
            Assert.That(record.Raw, Does.Not.Contain(victimToken));
            Assert.That(record.Raw, Does.Not.Contain(plantedSession.SessionHandle.ToString()));
        });
    }

    [Test]
    public async Task Login_WithoutCookie_ShouldWriteNoSessionRotatedRecord()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-d@example.com", Password);

        // Act
        var login = await LoginAsync(_auditedHttp, user.Email, cookie: null);
        var records = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.SessionRotated);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(records, Is.Empty);
        });
    }

    [Test]
    public async Task Login_WhenTheRotationAuditFails_ShouldReturn503_AndLeaveNoUsableSession()
    {
        // Arrange
        var attacker = await UserTestData.AddAsync(Factory, "attacker-e@example.com", Password);
        var plantedToken = SessionCookieValue(await LoginAsync(_http, attacker.Email, cookie: null));
        var victim = await UserTestData.AddAsync(Factory, "victim-e@example.com", Password);

        // Act
        var login = await LoginAsync(_failingAuditHttp, victim.Email, plantedToken);
        var plantedAfterLogin = await SendAsync(HttpMethod.Get, MeUrl, plantedToken);
        var victimSessions = await SessionTestData.GetForUserAsync(Factory, victim.Id);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(SessionCookieValue(login), Is.Null);
            Assert.That(plantedAfterLogin.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(victimSessions.Where(session => session.RevokedAt is null), Is.Empty);
        });
    }

    [Test]
    public async Task RotateCurrentSession_AfterPrivilegeChange_ShouldRejectTheOldCookie_AndAcceptTheNewOne()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-f@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);

        // Act
        var (result, newToken) = await RotateAsync(Factory, oldToken, user.Id, oldSession.SessionHandle);
        var oldAfterRotation = await SendAsync(HttpMethod.Get, MeUrl, oldToken);
        var newAfterRotation = await SendAsync(HttpMethod.Get, MeUrl, newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.True);
            Assert.That(newToken, Is.Not.EqualTo(oldToken));
            Assert.That(oldAfterRotation.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterRotation.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task RotateCurrentSession_ThenAccountIsBlocked_ShouldRejectBothCookies()
    {
        // Arrange: the admin ID must be one of Stub:AdminIds of appsettings.Development.json, as in
        // Integration/Accounts/AccountStatusChangeIntegrationTests.
        var adminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var admin = await UserTestData.AddAdministratorAsync(Factory, adminId, "admin-a@example.com");
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var user = await UserTestData.AddAsync(Factory, "victim-g@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        var (_, newToken) = await RotateAsync(Factory, oldToken, user.Id, oldSession.SessionHandle);

        // Act
        var block = await SendAsync(
            HttpMethod.Put, $"/api/admin/accounts/{user.Id}/status", adminSession.RawToken, new { status = "BLOCKED" });
        var oldAfterBlock = await SendAsync(HttpMethod.Get, MeUrl, oldToken);
        var newAfterBlock = await SendAsync(HttpMethod.Get, MeUrl, newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(block.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(oldAfterBlock.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterBlock.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task RotateCurrentSession_ThenLogoutOnTheNewCookie_ShouldRejectTheNewCookie()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-h@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        var (_, newToken) = await RotateAsync(Factory, oldToken, user.Id, oldSession.SessionHandle);

        // Act
        var logout = await SendAsync(HttpMethod.Post, "/api/auth/logout", newToken);
        var newAfterLogout = await SendAsync(HttpMethod.Get, MeUrl, newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
            Assert.That(newAfterLogout.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        });
    }

    [Test]
    public async Task RotateCurrentSession_WithAnOldSession_ShouldKeepItsAbsoluteExpiry()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-i@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(
            Factory, user.Id, AuthLevel.Active, TimeSpan.FromHours(3));

        // Act
        var (_, newToken) = await RotateAsync(Factory, oldToken, user.Id, oldSession.SessionHandle);
        var newSession = await SessionTestData.FindByTokenAsync(Factory, newToken);

        // Assert
        Assert.That(newSession?.ExpiresAt, Is.EqualTo(oldSession.ExpiresAt).Within(TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task RotateCurrentSession_WithAnOldSession_ShouldAuditWithoutTokenOrHandle()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-j@example.com", Password);
        var (oldToken, oldSession) = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);

        // Act
        var (result, newToken) = await RotateAsync(_audited, oldToken, user.Id, oldSession.SessionHandle);
        var record = (await AuditTestData.RowsAsync(user.Id, AuditEventTypes.SessionRotated)).Single();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(result.Rotated, Is.True);
            Assert.That(record.Raw, Does.Not.Contain(oldToken));
            Assert.That(record.Raw, Does.Not.Contain(newToken));
            Assert.That(record.Raw, Does.Not.Contain(oldSession.SessionHandle.ToString()));
        });
    }

    // IDN-11 / IDN-18 through HTTP: turning MFA on after the password step-up (#252) rotates the session.

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_AfterPasswordStepUp_ShouldRejectTheOldCookie_AndAcceptTheNewOne()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-m@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_http, user.Email, cookie: null))!;
        var secret = await EnrollAndReadSecretAsync(_http, oldToken);

        // Act
        var confirm = await SendAsync(
            _http, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.CurrentCode(secret) });
        var newToken = SessionCookieValue(confirm);
        var oldAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, oldToken);
        var newAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(newToken, Is.Not.Null.And.Not.EqualTo(oldToken));
            Assert.That(CookieValue(confirm, CsrfToken.ReadableCookieName), Is.Not.Null.And.Not.Empty,
                "the hook issues a CSRF token for the new session");
            Assert.That(oldAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_WithInvalidCode_ShouldNotRotate_AndKeepTheOldCookie()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-n@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_http, user.Email, cookie: null))!;
        var secret = await EnrollAndReadSecretAsync(_http, oldToken);

        // Act
        var confirm = await SendAsync(
            _http, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.WrongCode(secret) });
        var oldAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, oldToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(SessionCookieValue(confirm), Is.Null);
            Assert.That(oldAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_AfterPasswordStepUp_ShouldAuditTheReauthRotation_WithoutTokenOrHandle()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-o@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_auditedHttp, user.Email, cookie: null))!;
        var session = (await SessionTestData.GetForUserAsync(Factory, user.Id)).Single();
        var secret = await EnrollAndReadSecretAsync(_auditedHttp, oldToken);

        // Act
        var confirm = await SendAsync(
            _auditedHttp, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.CurrentCode(secret) });
        var newToken = SessionCookieValue(confirm)!;
        var record = (await AuditTestData.RowsAsync(user.Id, AuditEventTypes.SessionRotated)).Single();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(record.Raw, Does.Contain("reauth_for_sensitive_change"));
            Assert.That(record.Raw, Does.Not.Contain(oldToken));
            Assert.That(record.Raw, Does.Not.Contain(newToken));
            Assert.That(record.Raw, Does.Not.Contain(session.SessionHandle.ToString()));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_AfterPasswordStepUp_ShouldCommitMfaWithBothAuditRecords()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-q@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_http, user.Email, cookie: null))!;
        var otherDevice = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.Active);
        var secret = await EnrollAndReadSecretAsync(_http, oldToken);
        var oldPair = await CsrfPair.FetchAsync(_http, oldToken);
        using var confirmRequest = new HttpRequestMessage(HttpMethod.Post, MfaEnrollConfirmUrl)
        {
            Content = JsonContent.Create(new { Code = MfaTestData.CurrentCode(secret) })
        };
        oldPair.ApplyTo(confirmRequest, oldToken);

        // Act
        var confirm = await _http.SendAsync(confirmRequest);
        var newToken = SessionCookieValue(confirm);
        var issuedCsrf = CookieValue(confirm, CsrfToken.ReadableCookieName);
        var credentials = await GetAsync<MfaCredentials>(user.Id);
        var enabled = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.AuthMfaEnabled);
        var rotated = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.SessionRotated);
        var oldAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, oldToken);
        var newAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, newToken);
        using var withOldCsrf = RevokeRequest(otherDevice.Session);
        oldPair.ApplyTo(withOldCsrf, newToken);
        var revokeWithOldCsrf = await _http.SendAsync(withOldCsrf);
        using var withNewCsrf = RevokeRequest(otherDevice.Session);
        (oldPair with { Token = issuedCsrf! }).ApplyTo(withNewCsrf, newToken);
        var revokeWithNewCsrf = await _http.SendAsync(withNewCsrf);

        // Assert
        // Both records go through the transactional writer in the enrollment's transaction, so the default host
        // stores them in PostgreSQL even though its trusted writer is replaced.
        Assert.Multiple(() =>
        {
            Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(newToken, Is.Not.Null.And.Not.EqualTo(oldToken));
            Assert.That(issuedCsrf, Is.Not.Null.And.Not.Empty);
            Assert.That(credentials!.MfaEnabled, Is.True);
            Assert.That(credentials.PendingTotpSecretCiphertext, Is.Null);
            Assert.That(enabled.Select(row => row.Outcome), Is.EqualTo(new[] { "Success" }));
            Assert.That(rotated.Select(row => row.Outcome), Is.EqualTo(new[] { "Success" }));
            Assert.That(rotated.Single().Raw, Does.Contain("reauth_for_sensitive_change"));
            Assert.That(oldAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            // US-15: the CSRF token is bound to the session, so only the one issued with the new cookie works.
            Assert.That(revokeWithOldCsrf.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(revokeWithNewCsrf.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_WhenTheRotationAuditFails_ShouldReturn503_KeepTheCookie_AndChangeNothing()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-p@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_failingAuditHttp, user.Email, cookie: null))!;
        var secret = await EnrollAndReadSecretAsync(_failingAuditHttp, oldToken);
        var sessionBefore = (await SessionTestData.GetForUserAsync(Factory, user.Id)).Single();
        var credentialsBefore = await GetAsync<MfaCredentials>(user.Id);

        // Act
        var confirm = await SendAsync(
            _failingAuditHttp, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.CurrentCode(secret) });
        var body = await confirm.Content.ReadAsStringAsync();
        var sessionAfter = (await SessionTestData.GetForUserAsync(Factory, user.Id)).Single();
        var credentialsAfter = await GetAsync<MfaCredentials>(user.Id);
        var enabled = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.AuthMfaEnabled);
        var oldAfterConfirm = await SendAsync(HttpMethod.Get, MeUrl, oldToken);

        // Assert
        // IDN-11: the rotation runs in the enrollment's transaction, so its failure rolls back MFA as well, and the
        // revocation of the old session with it. Nothing changed, so the client keeps its cookie and may retry.
        Assert.Multiple(() =>
        {
            Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(body, Does.Contain("mfa_unavailable"));
            Assert.That(SessionCookieValue(confirm), Is.Null, "the response leaves the session cookie alone");
            Assert.That(CookieValue(confirm, CsrfToken.ReadableCookieName), Is.Null,
                "the response leaves the CSRF token alone");
            Assert.That(credentialsAfter!.MfaEnabled, Is.False);
            Assert.That(credentialsAfter.TotpSecretCiphertext, Is.Null);
            Assert.That(credentialsAfter.PendingTotpSecretCiphertext,
                Is.EqualTo(credentialsBefore!.PendingTotpSecretCiphertext));
            Assert.That(credentialsAfter.PendingEnrollmentExpiresAt,
                Is.EqualTo(credentialsBefore.PendingEnrollmentExpiresAt));
            Assert.That(credentialsAfter.LastTotpTimeStep, Is.EqualTo(credentialsBefore.LastTotpTimeStep));
            Assert.That(sessionAfter.Id, Is.EqualTo(sessionBefore.Id));
            Assert.That(sessionAfter.TokenHash, Is.EqualTo(sessionBefore.TokenHash));
            Assert.That(sessionAfter.AuthLevel, Is.EqualTo(sessionBefore.AuthLevel));
            Assert.That(sessionAfter.RevokedAt, Is.Null);
            Assert.That(sessionAfter.ExpiresAt, Is.EqualTo(sessionBefore.ExpiresAt));
            Assert.That(oldAfterConfirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            // Only the refusal outside the transaction is stored; the Success record was rolled back.
            Assert.That(enabled.Select(row => row.Outcome), Is.EqualTo(new[] { "Failure" }));
            Assert.That(enabled.Single().Raw, Does.Contain("session_rotation_failed"));
        });
    }

    [Test]
    [Category("IDN-06")]
    public async Task MfaEnrollConfirm_RetryAfterAFailedRotationAudit_ShouldEnableMfa_AndRotateTheSession()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "victim-r@example.com", Password);
        var oldToken = SessionCookieValue(await LoginAsync(_failingAuditHttp, user.Email, cookie: null))!;
        var secret = await EnrollAndReadSecretAsync(_failingAuditHttp, oldToken);
        var failed = await SendAsync(
            _failingAuditHttp, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.CurrentCode(secret) });
        Assert.That(failed.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));

        // Act
        // The same database through the host whose audit works again: the retry uses the kept cookie and a fresh code.
        var retry = await SendAsync(
            _http, HttpMethod.Post, MfaEnrollConfirmUrl, oldToken, new { Code = MfaTestData.NextCode(secret) });
        var newToken = SessionCookieValue(retry);
        var credentials = await GetAsync<MfaCredentials>(user.Id);
        var oldAfterRetry = await SendAsync(HttpMethod.Get, MeUrl, oldToken);
        var newAfterRetry = await SendAsync(HttpMethod.Get, MeUrl, newToken);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(credentials!.MfaEnabled, Is.True);
            Assert.That(newToken, Is.Not.Null.And.Not.EqualTo(oldToken));
            Assert.That(oldAfterRetry.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(newAfterRetry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    // The hook directly, with the HttpContext a controller would pass after re-authentication (IDN-18): the cookie
    // of an Active session and the validated session SessionCheckMiddleware would have stored. The HTTP caller
    // (POST /api/auth/mfa/enroll/confirm) is covered by the MfaEnrollConfirm_* tests above.
    private static async Task<(PrivilegeRotationResult Result, string NewToken)> RotateAsync(
        WebApplicationFactory<Program> host, string token, Guid userId, Guid sessionHandle)
    {
        // One request scope, as a controller would have.
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var httpContext = new DefaultHttpContext { RequestServices = services };
        httpContext.Request.Headers.Append("Cookie", $"{SessionCookie.Name}={token}");
        httpContext.Items[SessionHttpContextItems.Session] = new ValidateSession(sessionHandle, userId, AuthLevel.Active);
        services.GetRequiredService<IHttpContextAccessor>().HttpContext = httpContext;

        var result = await services.GetRequiredService<ISessionPrivilegeChangeRotation>().RotateCurrentSessionAsync(
            httpContext, RotationTrigger.ReauthenticatedForSensitiveChange, SessionPrivilegeLevel.Elevated);
        var newToken = SetCookieHeaderValue.ParseList(httpContext.Response.Headers.SetCookie.OfType<string>().ToList())
            .Single(cookie => cookie.Name == SessionCookie.Name).Value.ToString();
        return (result, newToken);
    }

    // A variant of the host that writes audit rows to PostgreSQL, so session.rotated can be read back.
    private static WebApplicationFactory<Program> HostWithRealAudit() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));

    // Cookies are sent explicitly per request, so no cookie jar can hide a stale or a planted cookie.
    private static HttpClient NoCookieClient(WebApplicationFactory<Program> host) =>
        host.CreateCsrfClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

    // A variant of the host whose session.rotated writer reports a failed write, as AuditSessionSecurityAuditWriter
    // does. Its trusted writer is the real one, so a refusal recorded outside the enrollment's transaction
    // (auth.mfa.enabled Failure) can be read back.
    private static WebApplicationFactory<Program> HostWithFailingRotationAudit()
    {
        var writer = new Mock<ISessionSecurityAuditWriter>(MockBehavior.Strict);
        writer.Setup(w => w.TryWriteAsync(It.IsAny<SessionSecurityAuditEntry>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        return Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ISessionSecurityAuditWriter>();
            services.AddSingleton(writer.Object);
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email, string? cookie)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, LoginUrl)
        {
            Content = JsonContent.Create(new { Email = email, Password })
        };
        if (cookie is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={cookie}");
        return await client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string? token, object? body = null) =>
        SendAsync(_http, method, url, token, body);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, string? token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    // IDN-06 (#252): POST /api/auth/mfa/enroll with the password step-up; returns the TOTP secret from the URI.
    private static async Task<string> EnrollAndReadSecretAsync(HttpClient client, string token)
    {
        var enroll = await SendAsync(client, HttpMethod.Post, MfaEnrollUrl, token, new { Password });
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await enroll.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        var secret = HttpUtility.ParseQueryString(new Uri(body!.Uri).Query)["secret"];
        Assert.That(secret, Is.Not.Null.And.Not.Empty);
        return secret!;
    }

    private static HttpRequestMessage RevokeRequest(Session session) =>
        new(HttpMethod.Delete, $"/api/auth/sessions/{session.SessionHandle}");

    private static string? SessionCookieValue(HttpResponseMessage response) =>
        CookieValue(response, SessionCookie.Name);

    private static string? CookieValue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values
                .Select(value => SetCookieHeaderValue.Parse(value))
                .SingleOrDefault(cookie => cookie.Name == name)?.Value.ToString()
            : null;
}
