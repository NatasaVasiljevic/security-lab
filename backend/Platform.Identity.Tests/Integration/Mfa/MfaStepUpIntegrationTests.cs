using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Platform.Api.Contracts.Identity;
using Platform.Audit.Application;
using Platform.Audit.Contracts;
using Platform.Identity.Options.Login;
using Platform.Identity.Testing;
using Platform.Identity.Tests.Helpers;

namespace Platform.Identity.Tests.Integration.Mfa;

/// <summary>
/// IDN-06 (#252): the step-up before MFA enrollment. <c>POST /api/auth/mfa/enroll</c> needs the current password of
/// the session's account; a wrong one is refused like every other refusal, stores no enrollment and counts toward
/// the IDN-05 account lockout.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-06")]
public sealed class MfaStepUpIntegrationTests : MfaIntegrationTestBase
{
    private const string WrongPassword = "Wrong-Password-9!";

    // The IDN-05 threshold the host really runs with, not the class default (section 5.2.1).
    private static int _maxFailedAccessAttempts;

    [OneTimeSetUp]
    public void ReadLockoutThreshold() =>
        _maxFailedAccessAttempts = GetService<IOptions<IdentityLockoutOptions>>().Value.MaxFailedAccessAttempts;

    [Test]
    public async Task Enroll_WithCorrectPassword_ShouldReturn200_AndOtpauthUri()
    {
        // Arrange
        await LoginAsAsync("mfa-step-up-ok@platform.com");

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<MfaEnrollResponse>();
        Assert.That(body!.Uri, Does.StartWith("otpauth://totp/"));
    }

    [Test]
    public async Task Enroll_WithWrongPassword_ShouldReturn401_AndKeepTheSession_AndStoreNoEnrollment_AndChargeOneAttempt()
    {
        // Arrange
        const string email = "mfa-step-up-wrong@platform.com";
        await LoginAsAsync(email);
        var user = await UserTestData.GetByEmailAsync(Factory, email);

        // Act
        var response = await EnrollAsync(WrongPassword);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var content = await response.Content.ReadAsStringAsync();
        Assert.That(content, Does.Contain("invalid_mfa").And.Not.Contain(WrongPassword));
        // IDN-07: a wrong step-up password does not sign the user out; only a session that is gone does.
        Assert.That(SessionCookieRemoved(response), Is.False, "the session cookie is kept");
        Assert.That(await GetCurrentSessionAsync(), Has.Property("RevokedAt").Null);
        Assert.That(await GetCredentialsAsync(user!.Id), Is.Null, "no pending enrollment is stored");
        Assert.That((await UserTestData.GetAsync(Factory, user.Id))!.FailedLoginCount, Is.EqualTo(1),
            "the wrong password is charged to the IDN-05 counter");
    }

    [Test]
    public async Task Enroll_WithoutPassword_ShouldReturn400_AndChargeNoAttempt()
    {
        // Arrange
        const string email = "mfa-step-up-missing@platform.com";
        await LoginAsAsync(email);
        var user = await UserTestData.GetByEmailAsync(Factory, email);

        // Act
        var response = await EnrollAsync(password: null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(await GetCredentialsAsync(user!.Id), Is.Null);
        Assert.That((await UserTestData.GetAsync(Factory, user.Id))!.FailedLoginCount, Is.Zero);
    }

    [Test]
    [Category("IDN-05")]
    public async Task Enroll_RepeatedWrongPasswords_ShouldLockAccount_AndRefuseCorrectPassword()
    {
        // Arrange
        const string email = "mfa-step-up-lockout@platform.com";
        await LoginAsAsync(email);
        var user = await UserTestData.GetByEmailAsync(Factory, email);
        for (var attempt = 0; attempt < _maxFailedAccessAttempts; attempt++)
            await EnrollAsync(WrongPassword);

        // Act
        // The cookie still works, but a locked account gets the same 401 even with the correct password.
        var enroll = await EnrollAsync();

        // Assert
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await GetCredentialsAsync(user!.Id), Is.Null);
        // The lockout is stored on the account, where login reads it (login refusal: LoginLockoutIntegrationTests).
        Assert.That((await UserTestData.GetAsync(Factory, user.Id))!.LockoutEnd, Is.GreaterThan(DateTimeOffset.UtcNow));
    }

    [Test]
    [Category("IDN-05")]
    public async Task Enroll_WrongPasswordAfterWrongLoginsBelowThreshold_ShouldReturn401_AndLockAccount()
    {
        // Arrange
        const string email = "mfa-step-up-shared-counter@platform.com";
        await LoginAsAsync(email);
        var user = await UserTestData.GetByEmailAsync(Factory, email);
        // Login and enroll share one counter: Max - 1 wrong logins leave room for exactly one more failure.
        await FailLoginsAsync(email, _maxFailedAccessAttempts - 1);

        // Act
        var enroll = await EnrollAsync(WrongPassword);

        // Assert
        Assert.That(enroll.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        // The lockout is stored on the account, where login reads it (login refusal: LoginLockoutIntegrationTests).
        Assert.That((await UserTestData.GetAsync(Factory, user!.Id))!.LockoutEnd, Is.GreaterThan(DateTimeOffset.UtcNow));
    }

    [Test]
    [Category("IDN-05")]
    public async Task Enroll_CorrectPasswordAfterWrongLogins_ShouldReturn200_AndResetFailedLoginCount()
    {
        // Arrange
        const string email = "mfa-step-up-reset@platform.com";
        await LoginAsAsync(email);
        var user = await UserTestData.GetByEmailAsync(Factory, email);
        await FailLoginsAsync(email, _maxFailedAccessAttempts - 1);
        Assert.That((await UserTestData.GetAsync(Factory, user!.Id))!.FailedLoginCount,
            Is.EqualTo(_maxFailedAccessAttempts - 1), "precondition: the wrong logins were counted");

        // Act
        var response = await EnrollAsync();

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        // A proven password clears the counter, as a successful login does (IDN-02_TOTP_MFA.md §3.1).
        Assert.That((await UserTestData.GetAsync(Factory, user.Id))!.FailedLoginCount, Is.Zero);
    }

    [Test]
    [Category("US-23")]
    public async Task Enroll_RepeatedWrongPasswordsThenCorrectOne_ShouldAuditEachRefusalWithReason_AndWithoutPassword()
    {
        // Arrange
        const string email = "mfa-step-up-audit@platform.com";
        var user = await UserTestData.AddAsync(Factory, email, Password);
        var session = await SessionTestData.CreateAsync(Factory, user.Id);
        using var host = HostWithRealAuditWriter();
        using var client = host.CreateCsrfClient();
        for (var attempt = 0; attempt < _maxFailedAccessAttempts; attempt++)
            await PostWithSessionAsync("/api/auth/mfa/enroll", session.RawToken, new { Password = WrongPassword }, client);

        // Act
        // The account is locked now, so even the correct password is refused as account_locked.
        var locked = await PostWithSessionAsync("/api/auth/mfa/enroll", session.RawToken, new { Password }, client);

        // Assert
        Assert.That(locked.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var rows = await AuditTestData.RowsAsync(user.Id, AuditEventTypes.AuthMfaEnrollmentStarted);
        Assert.That(rows, Has.Count.EqualTo(_maxFailedAccessAttempts + 1));
        // The attempt that reaches the threshold already comes back as LockedOut, so it is audited as
        // account_locked: Max - 1 wrong passwords, then the locking attempt and the correct password.
        Assert.That(rows.Count(row => row.Raw.Contains("invalid_password")), Is.EqualTo(_maxFailedAccessAttempts - 1));
        Assert.That(rows.Count(row => row.Raw.Contains("account_locked")), Is.EqualTo(2));
        foreach (var row in rows)
        {
            Assert.That(row.Outcome, Is.EqualTo("Failure"));
            Assert.That(row.ActorKind, Is.EqualTo("User"));
            Assert.That(row.ActorId, Is.EqualTo(user.Id));
            // AUD-03: neither password, nor the e-mail, is in the record.
            Assert.That(row.Raw, Does.Not.Contain(WrongPassword).And.Not.Contain(Password).And.Not.Contain(email));
        }
    }

    // Wrong logins through a client of their own, so the session cookie of the shared client stays untouched.
    private static async Task FailLoginsAsync(string email, int times)
    {
        using var client = Factory.CreateCsrfClient();
        for (var attempt = 0; attempt < times; attempt++)
        {
            var response = await client.PostAsJsonAsync("/api/auth/login", new { Email = email, Password = WrongPassword });
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        }
    }

    // #113: the shared factory replaces ITrustedAuditWriter with a mock that stores nothing. The audit test reads
    // the real rows, so its host restores the real writer; ConnectionStrings:Audit is the test database.
    private static WebApplicationFactory<Program> HostWithRealAuditWriter() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));
}
