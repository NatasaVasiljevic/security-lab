using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Moq;
using Platform.Audit.Application;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Helpers.Mfa;
using Platform.Identity.Options.Login;
using Platform.Identity.Options.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Testing;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Integration.Accounts;

/// <summary>
/// IDN-05 administrator unlock against a real PostgreSQL database and the real host: the lockout cleared by the
/// admin endpoint is the lockout login reads, and the Audit record is atomic with the change.
/// Accounts are locked through <see cref="UserTestData.LockAsync"/>, so the per-IP login limiter plays no part in
/// the arrangement.
/// </summary>
[TestFixture]
[Category("IDN-05")]
[NonParallelizable]
public sealed class AccountUnlockIntegrationTests : IntegrationTestBase
{
    // Must be an id in Stub:AdminIds of appsettings.Development.json.
    private static readonly Guid AdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string Password = "Password123!";
    private const string WrongPassword = "Wrong-Password123!";

    private int _maxFailedAttempts;
    private int _maxFailedMfaAttempts;

    [OneTimeSetUp]
    public async Task MigrateAuditSchema() =>
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);

    // The threshold the host really runs with.
    [OneTimeSetUp]
    public void ReadLockoutThreshold() =>
        _maxFailedAttempts = GetService<IOptions<IdentityLockoutOptions>>().Value.MaxFailedAccessAttempts;

    // IDN-05 (#270): the MFA threshold the host really runs with.
    [OneTimeSetUp]
    public void ReadMfaLockoutThreshold() =>
        _maxFailedMfaAttempts = GetService<IOptions<MfaLockoutOptions>>().Value.MaxFailedAttempts;

    [Test]
    public async Task Unlock_LockedAccount_ShouldReturn200_AndAllowLogin_AndAuditSuccess()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await LockAsync(student.Id, failedLogins: 2);
        var lockedUntil = (await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd!.Value;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var loginWhileLocked = await LoginAsync(student.Email, Password);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(loginWhileLocked.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized),
            "the correct password is refused while the account is locked");
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadFromJsonAsync<UnlockResponse>();
        Assert.That(body, Is.EqualTo(new UnlockResponse(student.Id, true)));

        var stored = (await UserTestData.GetAsync(Factory, student.Id))!;
        Assert.That(stored.LockoutEnd, Is.Null);
        Assert.That(stored.FailedLoginCount, Is.Zero);
        Assert.That(stored.Status, Is.EqualTo(AccountStatus.Active), "an unlock does not change the status");

        Assert.That((await LoginAsync(student.Email, Password)).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        var record = (await UnlockRowsAsync(student.Id)).Single();
        var details = DetailsOf(record);
        Assert.That(record.Outcome, Is.EqualTo("Success"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(details, Does.Contain("lockoutEnd").And.Not.Contain(student.Email));
        using var auditDetails = JsonDocument.Parse(details);
        Assert.That(auditDetails.RootElement.GetProperty("lockoutKind").GetString(), Is.EqualTo("password"));
        // The exact value that was cleared, in UTC, with the microseconds PostgreSQL stored.
        Assert.That(auditDetails.RootElement.GetProperty("lockoutEnd").GetString(), Is.EqualTo(InAudit(lockedUntil)));
    }

    [Test]
    public async Task Unlock_MfaLockedOnly_ShouldReturn200_AndClearMfaLockout_AndAuditKindMfa()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await MfaTestData.AddEnabledAsync(Factory, student.Id, TotpHelpers.GenerateSecret());
        await MfaTestData.LockAsync(Factory, student.Id, _maxFailedMfaAttempts, TimeSpan.FromMinutes(15));
        var mfaLockedUntil = (await GetAsync<MfaCredentials>(student.Id))!.MfaLockedUntil!.Value;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await response.Content.ReadFromJsonAsync<UnlockResponse>(), Is.EqualTo(new UnlockResponse(student.Id, true)));

        var credentials = (await GetAsync<MfaCredentials>(student.Id))!;
        Assert.That(credentials.MfaFailedAttempts, Is.Zero);
        Assert.That(credentials.MfaLockedUntil, Is.Null);
        Assert.That(credentials.MfaEnabled, Is.True, "an unlock does not turn MFA off");
        var account = (await UserTestData.GetAsync(Factory, student.Id))!;
        Assert.That(account.LockoutEnd, Is.Null, "the password lockout stays as it was");

        var record = (await UnlockRowsAsync(student.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Success"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        using var details = JsonDocument.Parse(DetailsOf(record));
        Assert.That(details.RootElement.GetProperty("lockoutKind").GetString(), Is.EqualTo("mfa"));
        // The exact value that was cleared, in UTC, with the microseconds PostgreSQL stored.
        Assert.That(details.RootElement.GetProperty("lockoutEnd").GetString(), Is.EqualTo(InAudit(mfaLockedUntil)));
    }

    // IDN-05 (#270): an administrator unlock ends the MFA lockout, so the correct code works again without waiting.
    [Test]
    public async Task Unlock_MfaLockedOnly_ShouldReturn200_AndCorrectCodeWorksAgain()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var secret = TotpHelpers.GenerateSecret();
        await MfaTestData.AddEnabledAsync(Factory, student.Id, secret);
        await MfaTestData.LockAsync(Factory, student.Id, _maxFailedMfaAttempts, TimeSpan.FromMinutes(15));
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // While locked no code is checked and no step is consumed (MfaService.VerifyAsync), so the same current
        // code is still unused after the unlock.
        var loginWhileLocked = await LoginAsync(student.Email, Password);
        var verifyWhileLocked = await PostWithSessionAsync("/api/auth/mfa/verify",
            SessionTokenFrom(loginWhileLocked), new { Code = MfaTestData.CurrentCode(secret) });

        // Act
        var unlock = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);
        var login = await LoginAsync(student.Email, Password);
        var verify = await PostWithSessionAsync("/api/auth/mfa/verify",
            SessionTokenFrom(login), new { Code = MfaTestData.CurrentCode(secret) });

        // Assert
        Assert.That(loginWhileLocked.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the password is not locked");
        Assert.That(verifyWhileLocked.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized),
            "the correct code is refused while the second factor is locked");
        Assert.That(unlock.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(verify.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var session = await SessionTestData.FindByTokenAsync(Factory, SessionTokenFrom(verify));
        Assert.That(session, Is.Not.Null);
        Assert.That(session!.AuthLevel, Is.EqualTo(AuthLevel.Active));
        Assert.That(session.RevokedAt, Is.Null);
    }

    [Test]
    public async Task Unlock_PasswordAndMfaLocked_ShouldReturn200_AndClearBoth_AndAuditKindBoth()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await MfaTestData.AddEnabledAsync(Factory, student.Id, TotpHelpers.GenerateSecret());
        await LockAsync(student.Id, failedLogins: 2);
        // The MFA lockout ends later than the password lockout (15 minutes), so it is the one in the record.
        await MfaTestData.LockAsync(Factory, student.Id, _maxFailedMfaAttempts, TimeSpan.FromMinutes(30));
        var mfaLockedUntil = (await GetAsync<MfaCredentials>(student.Id))!.MfaLockedUntil!.Value;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var account = (await UserTestData.GetAsync(Factory, student.Id))!;
        Assert.That(account.LockoutEnd, Is.Null);
        Assert.That(account.FailedLoginCount, Is.Zero);
        var credentials = (await GetAsync<MfaCredentials>(student.Id))!;
        Assert.That(credentials.MfaLockedUntil, Is.Null);
        Assert.That(credentials.MfaFailedAttempts, Is.Zero);

        var record = (await UnlockRowsAsync(student.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Success"));
        using var details = JsonDocument.Parse(DetailsOf(record));
        Assert.That(details.RootElement.GetProperty("lockoutKind").GetString(), Is.EqualTo("both"));
        Assert.That(details.RootElement.GetProperty("lockoutEnd").GetString(), Is.EqualTo(InAudit(mfaLockedUntil)));
    }

    [Test]
    public async Task Unlock_ExpiredMfaLockout_ShouldReturn409_AndKeepMfaCounter_AndAuditFailure()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await MfaTestData.AddEnabledAsync(Factory, student.Id, TotpHelpers.GenerateSecret());
        await MfaTestData.LockAsync(Factory, student.Id, _maxFailedMfaAttempts, TimeSpan.FromMinutes(-1));
        var expiredAt = (await GetAsync<MfaCredentials>(student.Id))!.MfaLockedUntil;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("account_not_locked"));
        var credentials = (await GetAsync<MfaCredentials>(student.Id))!;
        Assert.That(credentials.MfaFailedAttempts, Is.EqualTo(_maxFailedMfaAttempts), "the MFA counter is not reset");
        Assert.That(credentials.MfaLockedUntil, Is.EqualTo(expiredAt));
        var record = (await UnlockRowsAsync(student.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Failure"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(DetailsOf(record), Does.Contain("not_locked"));
    }

    [Test]
    public async Task Unlock_MfaLocked_AuditUnavailable_ShouldReturn503_AndKeepMfaLockout()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await MfaTestData.AddEnabledAsync(Factory, student.Id, TotpHelpers.GenerateSecret());
        await MfaTestData.LockAsync(Factory, student.Id, _maxFailedMfaAttempts, TimeSpan.FromMinutes(15));
        var mfaLockedUntil = (await GetAsync<MfaCredentials>(student.Id))!.MfaLockedUntil;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var probe = new AuditProbe();
        var writer = FailingAuditWriter(GetService<ITransactionalAuditWriter>(), AuditFailurePoint.AfterWrite, probe);
        using var host = HostWithTransactionalAudit(writer.Object);
        using var client = host.CreateCsrfClient();

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken, client);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var credentials = (await GetAsync<MfaCredentials>(student.Id))!;
        Assert.That(credentials.MfaLockedUntil, Is.EqualTo(mfaLockedUntil));
        Assert.That(credentials.MfaFailedAttempts, Is.EqualTo(_maxFailedMfaAttempts));
        Assert.That(await UnlockRowsAsync(student.Id), Is.Empty);
        // The audit row did exist inside the transaction, so the rollback is what removed it.
        Assert.That(probe.Recorded, Is.True);
        Assert.That(probe.RowsInTransaction, Is.EqualTo(1));
    }

    [Test]
    public async Task Unlock_StudentCaller_ShouldReturn403_AndChangeNothing_AndAuditAccessDenied()
    {
        // Arrange
        var (_, student) = await ArrangeAdminAndStudentAsync();
        var other = await UserTestData.AddAsync(Factory, "other@example.com", Password);
        await LockAsync(other.Id);
        var lockedUntil = (await UserTestData.GetAsync(Factory, other.Id))!.LockoutEnd;
        var studentSession = await SessionTestData.CreateAsync(Factory, student.Id);
        using var host = HostWithRealAudit();
        using var client = host.CreateCsrfClient();

        // Act
        var response = await SendAsync(UnlockUrl(other.Id), studentSession.RawToken, client);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await UserTestData.GetAsync(Factory, other.Id))!.LockoutEnd, Is.EqualTo(lockedUntil));

        // ACC-05: the central Access middleware denies a non-administrator before the handler runs, so the denial
        // is recorded once as access.denied for the caller; UnlockAccount never starts and writes no account.unlocked row.
        Assert.That(await UnlockRowsAsync(other.Id), Is.Empty);
        var denial = (await AuditTestData.ActorRowsAsync(student.Id, AuditEventTypes.AccessDenied)).Single();
        Assert.That(denial.Outcome, Is.EqualTo("Denied"));
        Assert.That(DetailsOf(denial), Does.Contain("account.unlock"));
    }

    [Test]
    public async Task Unlock_WithoutSession_ShouldReturn401SessionInvalid_AndChangeNothing()
    {
        // Arrange
        var (_, student) = await ArrangeAdminAndStudentAsync();
        await LockAsync(student.Id);

        // Act
        var response = await Client.PostAsync(UnlockUrl(student.Id), content: null);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("session_invalid"));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd, Is.Not.Null);
        Assert.That(await UnlockRowsAsync(student.Id), Is.Empty);
    }

    // A stale session: an unknown token, or the administrator's own session after it was revoked.
    [TestCase(false)]
    [TestCase(true)]
    public async Task Unlock_StaleSession_ShouldReturn401SessionInvalid_AndClearCookie_AndChangeNothing(
        bool adminSessionWasRevoked)
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await LockAsync(student.Id);
        var lockedUntil = (await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd;
        var token = "not-a-session-token";
        if (adminSessionWasRevoked)
        {
            token = (await SessionTestData.CreateAsync(Factory, admin.Id)).RawToken;
            await RevokeSessionsAsync(admin.Id);
        }

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), token);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("session_invalid"));
        var cleared = response.Headers.TryGetValues("Set-Cookie", out var cookies)
            && cookies.Any(cookie => cookie.StartsWith($"{SessionCookie.Name}=", StringComparison.Ordinal)
                                     && cookie.Contains("1970", StringComparison.Ordinal));
        Assert.That(cleared, Is.True, "the rejected cookie is expired");
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd, Is.EqualTo(lockedUntil));
        Assert.That(await UnlockRowsAsync(student.Id), Is.Empty);
    }

    [Test]
    public async Task Unlock_AccountNotLocked_ShouldReturn409_AndAuditFailure()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("account_not_locked"));
        var record = (await UnlockRowsAsync(student.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Failure"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(DetailsOf(record), Does.Contain("not_locked"));
    }

    [Test]
    public async Task Unlock_ExpiredLockout_ShouldReturn409_AndKeepCounter_AndAuditFailure()
    {
        // Arrange
        // Failures after an expired lockout keep the old lockout_end and count up, so this state is real.
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await UserTestData.LockAsync(Factory, student.Id, failedLogins: 2, lockedFor: TimeSpan.FromMinutes(-1));
        var expiredAt = (await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("account_not_locked"));
        var stored = (await UserTestData.GetAsync(Factory, student.Id))!;
        Assert.That(stored.FailedLoginCount, Is.EqualTo(2), "the counter is not reset");
        Assert.That(stored.LockoutEnd, Is.EqualTo(expiredAt));
        var record = (await UnlockRowsAsync(student.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Failure"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(DetailsOf(record), Does.Contain("not_locked"));
    }

    [Test]
    public async Task Unlock_UnknownAccount_ShouldReturn404_AndAuditFailure()
    {
        // Arrange
        var (admin, _) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var unknown = Guid.NewGuid();

        // Act
        var response = await SendAsync(UnlockUrl(unknown), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("account_not_found"));
        var record = (await UnlockRowsAsync(unknown)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Failure"));
        Assert.That(DetailsOf(record), Does.Contain("account_not_found"));
    }

    [Test]
    public async Task Unlock_AdminOwnAccount_ShouldReturn409_AndKeepLockout()
    {
        // Arrange
        var (admin, _) = await ArrangeAdminAndStudentAsync();
        await LockAsync(admin.Id);
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(admin.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("self_change_not_allowed"));
        Assert.That((await UserTestData.GetAsync(Factory, admin.Id))!.LockoutEnd, Is.Not.Null);
        var record = (await UnlockRowsAsync(admin.Id)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Failure"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(DetailsOf(record), Does.Contain("self_change"));
    }

    [TestCase(AuditFailurePoint.BeforeWrite)]
    [TestCase(AuditFailurePoint.AfterWrite)]
    [TestCase(AuditFailurePoint.DatabaseErrorAfterWrite)]
    public async Task Unlock_AuditUnavailable_ShouldReturn503_AndRollBackUnlockAndAuditRow(
        AuditFailurePoint failurePoint)
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        await LockAsync(student.Id, failedLogins: 2);
        var lockedUntil = (await UserTestData.GetAsync(Factory, student.Id))!.LockoutEnd;
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var probe = new AuditProbe();
        var writer = FailingAuditWriter(GetService<ITransactionalAuditWriter>(), failurePoint, probe);
        using var host = HostWithTransactionalAudit(writer.Object);
        using var client = host.CreateCsrfClient();

        // Act
        var response = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken, client);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        var stored = (await UserTestData.GetAsync(Factory, student.Id))!;
        Assert.That(stored.LockoutEnd, Is.EqualTo(lockedUntil));
        Assert.That(stored.FailedLoginCount, Is.EqualTo(2));
        Assert.That(await UnlockRowsAsync(student.Id), Is.Empty);
        if (failurePoint != AuditFailurePoint.BeforeWrite)
        {
            // The audit row did exist inside the transaction, so the rollback is what removed it.
            Assert.That(probe.Recorded, Is.True);
            Assert.That(probe.RowsInTransaction, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task Login_AfterUnlock_ShouldLockAgainOnlyAfterAFullRunOfFailures()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        // Defence in depth: a real lockout already restarts the counter at 0 (both lockout paths do), so login
        // never leaves this state. The arrangement starts from the worst case anyway: if the unlock did not reset
        // the counter itself, a single failure after it would lock the account again.
        await LockAsync(student.Id, failedLogins: _maxFailedAttempts - 1);
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var unlock = await SendAsync(UnlockUrl(student.Id), adminSession.RawToken);
        for (var i = 0; i < _maxFailedAttempts - 1; i++)
            await LoginAsync(student.Email, WrongPassword);
        var afterAlmostFullRun = (await UserTestData.GetAsync(Factory, student.Id))!;
        await LoginAsync(student.Email, WrongPassword);
        var afterFullRun = (await UserTestData.GetAsync(Factory, student.Id))!;

        // Assert
        Assert.That(unlock.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(afterAlmostFullRun.LockoutEnd, Is.Null, "one failure short of the limit must not lock");
        Assert.That(afterAlmostFullRun.FailedLoginCount, Is.EqualTo(_maxFailedAttempts - 1));
        Assert.That(afterFullRun.LockoutEnd, Is.GreaterThan(DateTimeOffset.UtcNow));
    }

    // A lockout is separate from the status: ending it reopens neither a blocked nor an archived account.
    [TestCase(AccountStatus.Blocked)]
    [TestCase(AccountStatus.Archived)]
    public async Task Unlock_InactiveAccount_ShouldReturn200_AndKeepStatusAndSessions_AndLoginStaysRefused(
        AccountStatus status)
    {
        // Arrange
        var (admin, _) = await ArrangeAdminAndStudentAsync();
        var inactive = await UserTestData.AddAsync(Factory, "inactive@example.com", Password, status);
        var revoked = await SessionTestData.CreateAsync(Factory, inactive.Id);
        await RevokeSessionsAsync(inactive.Id);
        var revokedAt = (await SessionTestData.GetAsync(Factory, revoked.Session.Id))!.RevokedAt;
        Assert.That(revokedAt, Is.Not.Null);
        // Blocking revokes every session, so an open one is arranged: an unlock that revoked sessions would show here.
        var open = await SessionTestData.CreateAsync(Factory, inactive.Id);
        await LockAsync(inactive.Id, failedLogins: 2);
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);

        // Act
        var response = await SendAsync(UnlockUrl(inactive.Id), adminSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await response.Content.ReadFromJsonAsync<UnlockResponse>(), Is.EqualTo(new UnlockResponse(inactive.Id, true)));
        var stored = (await UserTestData.GetAsync(Factory, inactive.Id))!;
        Assert.That(stored.LockoutEnd, Is.Null);
        Assert.That(stored.FailedLoginCount, Is.Zero);
        Assert.That(stored.Status, Is.EqualTo(status), "an unlock does not change the status");
        Assert.That((await SessionTestData.GetAsync(Factory, open.Session.Id))!.RevokedAt, Is.Null, "no session is revoked");
        Assert.That((await SessionTestData.GetAsync(Factory, revoked.Session.Id))!.RevokedAt, Is.EqualTo(revokedAt),
            "a revoked session stays revoked");

        // The lockout is gone and the password is correct, so only the status refuses this login.
        var login = await LoginAsync(inactive.Email, Password);
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(await login.Content.ReadAsStringAsync(), Does.Contain("invalid_credentials"));
        Assert.That(login.Headers.Contains("Set-Cookie"), Is.False, "no session is issued");

        Assert.That((await UnlockRowsAsync(inactive.Id)).Single().Outcome, Is.EqualTo("Success"));
    }

    // ---------- Host variants ----------

    // AUD-01: the shared factory replaces ITrustedAuditWriter with a writer that stores nothing. The access.denied
    // test reads the real row, so the real writer is restored; ConnectionStrings:Audit is the test database.
    private static WebApplicationFactory<Program> HostWithRealAudit() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));

    // ---------- Audit writer that fails at an exact point ----------

    public enum AuditFailurePoint
    {
        /// <summary>The writer reports Unavailable without writing anything.</summary>
        BeforeWrite,

        /// <summary>The real row is written inside the transaction, then the writer reports Unavailable.</summary>
        AfterWrite,

        /// <summary>The real row is written inside the transaction, then the database raises an error.</summary>
        DatabaseErrorAfterWrite
    }

    /// <summary>What the failing writer saw inside the transaction; asserted in the test's Assert part.</summary>
    private sealed class AuditProbe
    {
        public bool Recorded { get; set; }

        public long RowsInTransaction { get; set; }
    }

    private static Mock<ITransactionalAuditWriter> FailingAuditWriter(
        ITransactionalAuditWriter realWriter, AuditFailurePoint failurePoint, AuditProbe probe)
    {
        var writer = new Mock<ITransactionalAuditWriter>(MockBehavior.Strict);
        writer.Setup(w => w.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(),
                It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .Returns(async (AuditEventDraft draft, AuditContext context, DbTransaction transaction, CancellationToken ct) =>
            {
                if (failurePoint == AuditFailurePoint.BeforeWrite)
                    return AuditWriteResult.Unavailable();

                var recorded = await realWriter.WriteAsync(draft, context, transaction, ct);
                probe.Recorded = recorded.IsRecorded;

                await using var check = transaction.Connection!.CreateCommand();
                check.Transaction = transaction;
                check.CommandText = "SELECT count(*) FROM audit.audit_events WHERE resource_id = @target";
                var target = check.CreateParameter();
                target.ParameterName = "target";
                target.Value = draft.Resource!.Id;
                check.Parameters.Add(target);
                probe.RowsInTransaction = Convert.ToInt64(await check.ExecuteScalarAsync(ct));

                if (failurePoint == AuditFailurePoint.DatabaseErrorAfterWrite)
                {
                    await using var failure = transaction.Connection.CreateCommand();
                    failure.Transaction = transaction;
                    failure.CommandText = "SELECT 1 / 0";
                    await failure.ExecuteNonQueryAsync(ct);
                }

                return AuditWriteResult.Unavailable();
            });
        return writer;
    }

    // ---------- Helpers ----------

    private sealed record UnlockResponse(Guid Id, bool Unlocked);

    /// <summary>Locks the account for 15 minutes; a non-zero <paramref name="failedLogins"/> is an arranged worst case.</summary>
    private static Task LockAsync(Guid accountId, int failedLogins = 0) =>
        UserTestData.LockAsync(Factory, accountId, failedLogins);

    private static async Task RevokeSessionsAsync(Guid userId)
    {
        var sessionManager = GetService<ISessionManager>();
        Assert.That(await sessionManager.RevokeAllForUser(userId, "test"), Is.EqualTo(1));
    }

    private static string UnlockUrl(Guid accountId) => $"/api/admin/accounts/{accountId}/unlock";

    /// <summary>A lockout end as the Audit record carries it: UTC, with the microseconds PostgreSQL stored.</summary>
    private static string InAudit(DateTimeOffset lockoutEnd) =>
        lockoutEnd.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);

    private static async Task<(UserAccount Admin, UserAccount Student)> ArrangeAdminAndStudentAsync()
    {
        var admin = await UserTestData.AddAdministratorAsync(Factory, AdminId, "admin@example.com");
        var student = await UserTestData.AddAsync(Factory, "student@example.com", Password);
        return (admin, student);
    }

    private static Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { Email = email, Password = password });

    private static async Task<HttpResponseMessage> SendAsync(string url, string token, HttpClient? client = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return await (client ?? Client).SendAsync(request);
    }

    private static Task<List<AuditTestData.Row>> UnlockRowsAsync(Guid accountId) =>
        AuditTestData.RowsAsync(accountId, AuditEventTypes.AccountUnlocked);

    /// <summary>The <c>details</c> object of an audit row, as JSON text.</summary>
    private static string DetailsOf(AuditTestData.Row row)
    {
        using var json = JsonDocument.Parse(row.Raw);
        return json.RootElement.GetProperty("details").GetRawText();
    }
}
