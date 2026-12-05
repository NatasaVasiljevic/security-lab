using System.Net;
using System.Net.Http.Json;
using System.Web;
using Microsoft.Extensions.DependencyInjection;
using Platform.Api.Contracts.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

/// <summary>IDN-06 US-17: enrollment (POST /api/auth/mfa/enroll) and its confirmation (/enroll/confirm), including parallel requests.</summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-06")]
public sealed class MfaEnrollmentIntegrationTests : MfaIntegrationTestBase
{
    [Test]
    public async Task Enroll_ActiveSession_ReturnsEnrollmentUri()
    {
        // Arrange
        await LoginAsAsync("mfa-enroll@platform.com");

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        Assert.That(body, Is.Not.Null);
        Assert.That(body!.Uri, Does.StartWith("otpauth://totp/"));

        var user = await UserTestData.GetByEmailAsync(Factory, "mfa-enroll@platform.com");
        Assert.That(user, Is.Not.Null);
        var credentials = await GetCredentialsAsync(user!.Id);
        Assert.That(credentials, Is.Not.Null);
        Assert.That(credentials!.MfaEnabled, Is.False);
        Assert.That(credentials.PendingTotpSecretCiphertext, Is.Not.Null);
    }

    [Test]
    public async Task Enroll_WithoutSession_ReturnsUnauthorized()
    {
        // Arrange
        ClearSessionCookie();

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task Enroll_AlreadyEnabled_ReturnsConflict()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-enroll-enabled@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    public async Task Enroll_MfaPendingSession_ReturnsUnauthorized()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-enroll-pending@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        await LoginExistingAsync("mfa-enroll-pending@platform.com");

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_WithMfaPendingSessionOfTeacher_ReturnsTotpUri()
    {
        // Arrange
        var user = await UserTestData.AddAsync(
            Factory, "mfa-enroll-required@platform.com", Password, role: AccountRole.Teacher);
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await Client.PostAsync("/api/auth/mfa/enroll/required", null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        Assert.That(body!.Uri, Does.StartWith("otpauth://totp/"));
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_MfaPendingSessionOfStudent_ReturnsUnauthorized()
    {
        // Arrange
        var user = await UserTestData.AddAsync(
            Factory, "mfa-enroll-required-student@platform.com", Password, role: AccountRole.Student);
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await Client.PostAsync("/api/auth/mfa/enroll/required", null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await GetCredentialsAsync(user.Id), Is.Null);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequired_MfaPendingSessionWithMfaEnabled_ReturnsUnauthorized_AndKeepsSecret()
    {
        // Arrange
        var user = await UserTestData.AddAsync(
            Factory, "mfa-enroll-required-enabled@platform.com", Password, role: AccountRole.Teacher);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var before = (await GetCredentialsAsync(user.Id))!;
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await Client.PostAsync("/api/auth/mfa/enroll/required", null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var after = (await GetCredentialsAsync(user.Id))!;
        Assert.That(after.MfaEnabled, Is.True);
        Assert.That(after.TotpSecretCiphertext, Is.EqualTo(before.TotpSecretCiphertext));
        Assert.That(after.PendingTotpSecretCiphertext, Is.Null);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequiredConfirm_MfaPendingSessionOfStudent_ReturnsUnauthorized_AndDoesNotEnableMfa()
    {
        // Arrange
        var secret = TotpHelpers.GenerateSecret();
        var user = await UserTestData.AddAsync(
            Factory, "mfa-confirm-required-student@platform.com", Password, role: AccountRole.Student);
        await MfaTestData.AddPendingAsync(Factory, user.Id, secret, DateTimeOffset.UtcNow.AddMinutes(5));
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await Client.PostAsJsonAsync(
            "/api/auth/mfa/enroll/required/confirm", new { Code = MfaTestData.CurrentCode(secret) });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await GetCredentialsAsync(user.Id))!.MfaEnabled, Is.False);
    }

    [Test]
    [Category("US-19")]
    public async Task EnrollRequiredConfirm_MfaPendingSessionWithMfaEnabled_ReturnsUnauthorized_AndKeepsSecret()
    {
        // Arrange
        var user = await UserTestData.AddAsync(
            Factory, "mfa-confirm-required-enabled@platform.com", Password, role: AccountRole.Teacher);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var before = (await GetCredentialsAsync(user.Id))!;
        var session = await SessionTestData.CreateAsync(Factory, user.Id, AuthLevel.MfaPending);
        SetSessionCookie(session.RawToken);

        // Act
        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/required/confirm", new { Code = "123456" });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var after = (await GetCredentialsAsync(user.Id))!;
        Assert.That(after.MfaEnabled, Is.True);
        Assert.That(after.TotpSecretCiphertext, Is.EqualTo(before.TotpSecretCiphertext));
    }

    [Test]
    public async Task Enroll_RepeatedBeforeConfirmation_ReturnsConflict()
    {
        // Arrange
        await LoginAsAsync("mfa-enroll-repeat@platform.com");
        var first = await EnrollAsync();

        // Act
        var second = await EnrollAsync();

        // Assert
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }

    [Test]
    [Category("US-17")]
    public async Task Enroll_TwoParallelFirstEnrollments_OneSucceeds_AndOneConflicts_AndNoServerError()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-enroll-parallel@platform.com", Password);
        var first = await SessionTestData.CreateAsync(Factory, user.Id);
        var second = await SessionTestData.CreateAsync(Factory, user.Id);

        // Act
        // The two requests race on purpose, so the act is the parallel pair, not one call.
        var responses = await Task.WhenAll(
            PostWithSessionAsync("/api/auth/mfa/enroll", first.RawToken, new { Password }),
            PostWithSessionAsync("/api/auth/mfa/enroll", second.RawToken, new { Password }));

        // Assert
        Assert.That(responses.Select(r => r.StatusCode),
            Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        await AssertStoredSecretMatchesTheReturnedUriAsync(user.Id, responses);
    }

    [Test]
    [Category("US-17")]
    public async Task Enroll_TwoParallelEnrollmentsOverAnExpiredOne_OneSucceeds_AndOneConflicts()
    {
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "mfa-enroll-parallel-expired@platform.com", Password);
        await MfaTestData.AddPendingAsync(
            Factory, user.Id, TotpHelpers.GenerateSecret(), DateTimeOffset.UtcNow.AddMinutes(-1));
        var first = await SessionTestData.CreateAsync(Factory, user.Id);
        var second = await SessionTestData.CreateAsync(Factory, user.Id);

        // Act
        // The two requests race on purpose, so the act is the parallel pair, not one call.
        var responses = await Task.WhenAll(
            PostWithSessionAsync("/api/auth/mfa/enroll", first.RawToken, new { Password }),
            PostWithSessionAsync("/api/auth/mfa/enroll", second.RawToken, new { Password }));

        // Assert
        Assert.That(responses.Select(r => r.StatusCode),
            Is.EquivalentTo(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }));
        await AssertStoredSecretMatchesTheReturnedUriAsync(user.Id, responses);
    }

    [Test]
    public async Task EnrollConfirm_ValidCode_EnablesMfa()
    {
        await LoginAsAsync("mfa-confirm@platform.com");
        var secret = await EnrollAndReadSecretAsync();
        var code = MfaTestData.CurrentCode(secret);

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = code });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var user = await UserTestData.GetByEmailAsync(Factory, "mfa-confirm@platform.com");
        Assert.That(user, Is.Not.Null);
        var credentials = await GetCredentialsAsync(user!.Id);
        Assert.That(credentials!.MfaEnabled, Is.True);
        Assert.That(credentials.PendingTotpSecretCiphertext, Is.Null);
    }

    [Test]
    public async Task EnrollConfirm_InvalidCode_ReturnsUnauthorizedAndKeepsMfaDisabled()
    {
        await LoginAsAsync("mfa-confirm-invalid@platform.com");
        await EnrollAndReadSecretAsync();

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "000000" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var user = await UserTestData.GetByEmailAsync(Factory, "mfa-confirm-invalid@platform.com");
        Assert.That(user, Is.Not.Null);
        Assert.That((await GetCredentialsAsync(user!.Id))!.MfaEnabled, Is.False);
    }

    [Test]
    public async Task EnrollConfirm_ExpiredEnrollment_ReturnsUnauthorized()
    {
        var user = await UserTestData.AddAsync(Factory, "mfa-confirm-expired@platform.com", Password);
        await MfaTestData.AddPendingAsync(
            Factory, user.Id, TotpHelpers.GenerateSecret(), DateTimeOffset.UtcNow.AddMinutes(-1));
        await LoginExistingAsync("mfa-confirm-expired@platform.com");

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "123456" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task EnrollConfirm_WithoutSession_ReturnsUnauthorized()
    {
        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "123456" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task EnrollConfirm_AlreadyEnabled_ReturnsUnauthorized()
    {
        var user = await UserTestData.AddAsync(Factory, "mfa-confirm-enabled@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, user.Id, TotpHelpers.GenerateSecret());
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        SetSessionCookie(session.RawToken);

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "123456" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    // enroll/confirm has no password step-up, so a cookie holder must not learn from it whether MFA is on.
    [Test]
    [Category("US-17")]
    public async Task EnrollConfirm_AlreadyEnabledAndWrongCode_ShouldReturnTheSameStatusAndBody()
    {
        // Arrange
        var pendingSecret = TotpHelpers.GenerateSecret();
        var pendingUser = await UserTestData.AddAsync(Factory, "mfa-confirm-same-pending@platform.com", Password);
        await MfaTestData.AddPendingAsync(Factory, pendingUser.Id, pendingSecret, DateTimeOffset.UtcNow.AddMinutes(5));
        var pendingSession = await SessionTestData.CreateAsync(Factory, pendingUser.Id);
        var enabledSecret = TotpHelpers.GenerateSecret();
        var enabledUser = await UserTestData.AddAsync(Factory, "mfa-confirm-same-enabled@platform.com", Password);
        await MfaTestData.AddEnabledAsync(Factory, enabledUser.Id, enabledSecret);
        var enabledSession = await SessionTestData.CreateAsync(Factory, enabledUser.Id);

        // Act
        var wrongCode = await PostWithSessionAsync("/api/auth/mfa/enroll/confirm", pendingSession.RawToken,
            new { Code = MfaTestData.WrongCode(pendingSecret) });
        var alreadyEnabled = await PostWithSessionAsync("/api/auth/mfa/enroll/confirm", enabledSession.RawToken,
            new { Code = MfaTestData.CurrentCode(enabledSecret) });
        var wrongCodeBody = await wrongCode.Content.ReadAsStringAsync();
        var alreadyEnabledBody = await alreadyEnabled.Content.ReadAsStringAsync();

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(wrongCode.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(wrongCodeBody, Does.Contain("invalid_mfa"));
            Assert.That(alreadyEnabled.StatusCode, Is.EqualTo(wrongCode.StatusCode));
            Assert.That(alreadyEnabledBody, Is.EqualTo(wrongCodeBody));
            Assert.That(alreadyEnabled.Content.Headers.ContentType?.ToString(),
                Is.EqualTo(wrongCode.Content.Headers.ContentType?.ToString()));
        });
    }

    [Test]
    public async Task EnrollConfirm_MissingCode_ReturnsBadRequest()
    {
        await LoginAsAsync("mfa-confirm-missing@platform.com");

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
    }

    [Test]
    [Category("US-17")]
    public async Task EnrollConfirm_WithoutEnrollment_ReturnsUnauthorized()
    {
        await LoginAsAsync("mfa-confirm-no-enroll@platform.com");

        var response = await Client.PostAsJsonAsync("/api/auth/mfa/enroll/confirm", new { Code = "123456" });

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("invalid_mfa"));
    }

    [Test]
    [Category("US-17")]
    public async Task EnrollConfirm_TwoParallelConfirmations_EnableMfaOnce()
    {
        var secret = TotpHelpers.GenerateSecret();
        var user = await UserTestData.AddAsync(Factory, "mfa-confirm-parallel@platform.com", Password);
        await MfaTestData.AddPendingAsync(Factory, user.Id, secret, DateTimeOffset.UtcNow.AddMinutes(5));
        var first = await SessionTestData.CreateAsync(Factory, user.Id);
        var second = await SessionTestData.CreateAsync(Factory, user.Id);
        var code = MfaTestData.CurrentCode(secret);

        var responses = await Task.WhenAll(
            PostWithSessionAsync("/api/auth/mfa/enroll/confirm", first.RawToken, new { Code = code }),
            PostWithSessionAsync("/api/auth/mfa/enroll/confirm", second.RawToken, new { Code = code }));

        Assert.That(responses.Count(r => r.StatusCode == HttpStatusCode.OK), Is.EqualTo(1));
        var credentials = await GetCredentialsAsync(user.Id);
        Assert.That(credentials!.MfaEnabled, Is.True);
        Assert.That(credentials.PendingTotpSecretCiphertext, Is.Null);
    }

    [Test]
    public async Task Enrollment_WithoutConfirmation_DoesNotEnableMfa()
    {
        await LoginAsAsync("mfa-enroll-only@platform.com");
        await EnrollAndReadSecretAsync();

        var logout = await Client.PostAsync("/api/auth/logout", null);
        Assert.That(logout.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        ClearSessionCookie();

        await LoginExistingAsync("mfa-enroll-only@platform.com");
        var me = await Client.GetAsync("/api/auth/me");

        Assert.That(me.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    [Category("US-19")]
    public async Task Login_TeacherWithoutMfa_EnrollsThenVerifiesAndGetsActiveSession()
    {
        // Arrange
        const string email = "teacher-forced-mfa@platform.com";
        await UserTestData.AddAsync(Factory, email, Password, role: AccountRole.Teacher);

        // Act & Assert: each step of the flow is checked before the next one.
        var login = await LoginAsync(email);
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var loginBody = await login.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.That(loginBody!.MfaRequired, Is.True);
        Assert.That(loginBody.MfaEnrollmentRequired, Is.True);
        SetSessionCookie(login);

        Assert.That((await Client.GetAsync("/api/auth/me")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        var enroll = await Client.PostAsync("/api/auth/mfa/enroll/required", null);
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var uri = (await enroll.Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri;
        var secret = HttpUtility.ParseQueryString(new Uri(uri).Query)["secret"]!;

        var confirm = await Client.PostAsJsonAsync(
            "/api/auth/mfa/enroll/required/confirm", new { Code = MfaTestData.CurrentCode(secret) });
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var verify = await Client.PostAsJsonAsync("/api/auth/mfa/verify", new { Code = MfaTestData.NextCode(secret) });
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        SetSessionCookie(verify);

        Assert.That((await Client.GetAsync("/api/auth/me")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    [Category("US-14")]
    [Category("US-19")]
    public async Task EnrollRequiredConfirm_AfterSessionExpiredAndNewLogin_AcceptsCodeFromFirstEnrollment()
    {
        // Arrange: the MfaPending session (5 min) ends while its enrollment (10 min) is still pending.
        const string email = "teacher-enroll-after-expiry@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password, role: AccountRole.Teacher);
        await LoginExistingAsync(email);
        var secret = HttpUtility.ParseQueryString(new Uri((await (await Client.PostAsync(
            "/api/auth/mfa/enroll/required", null)).Content.ReadFromJsonAsync<MfaEnrollResponse>())!.Uri).Query)["secret"]!;
        await SessionTestData.ExpireForUserAsync(Factory, user.Id);
        var expiredSessionConfirm = await Client.PostAsJsonAsync(
            "/api/auth/mfa/enroll/required/confirm", new { Code = MfaTestData.CurrentCode(secret) });
        await LoginExistingAsync(email);

        // Act
        var newEnrollment = await Client.PostAsync("/api/auth/mfa/enroll/required", null);
        var confirm = await Client.PostAsJsonAsync(
            "/api/auth/mfa/enroll/required/confirm", new { Code = MfaTestData.CurrentCode(secret) });

        // Assert: no new QR code until the first enrollment ends, but the code from the first one still confirms it.
        Assert.That(expiredSessionConfirm.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(newEnrollment.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(confirm.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await GetCredentialsAsync(user.Id))!.MfaEnabled, Is.True);
    }

    // The URI the user got is the enrollment that is stored, so the code from the app can confirm it.
    private static async Task AssertStoredSecretMatchesTheReturnedUriAsync(Guid userId, HttpResponseMessage[] responses)
    {
        var ok = responses.Single(r => r.StatusCode == HttpStatusCode.OK);
        var body = await ok.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        var secret = HttpUtility.ParseQueryString(new Uri(body!.Uri).Query)["secret"]!;
        var credentials = await GetAsync<MfaCredentials>(userId);
        using var scope = Factory.Services.CreateScope();
        var protector = scope.ServiceProvider.GetRequiredService<ITotpSecretProtector>();
        Assert.That(protector.Unprotect(credentials!.PendingTotpSecretCiphertext!), Is.EqualTo(secret));
    }
}
