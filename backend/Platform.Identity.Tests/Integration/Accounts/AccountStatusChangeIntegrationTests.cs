using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;
using Platform.Api.Services.Identity;
using Platform.Audit.Application;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Tests.Helpers;
using Platform.Identity.Testing;
using Platform.Identity.Exceptions.Sessions;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Sessions;

namespace Platform.Identity.Tests.Integration.Accounts;

/// <summary>
/// IDN-03 / UC-05 / SEC-03 against a real PostgreSQL database: the status written by the admin endpoint is the
/// status login reads, sessions are revoked in the same transaction, and the Audit record is atomic with both.
/// </summary>
[TestFixture]
[NonParallelizable]
[Category("IDN-03")]
public class AccountStatusChangeIntegrationTests : IntegrationTestBase
{
    // Must be an id in Stub:AdminIds of appsettings.Development.json.
    private static readonly Guid AdminId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private const string Password = "Password123!";
    private const string StatusChangedEvent = "account.status.changed";

    [OneTimeSetUp]
    public async Task MigrateAuditSchema() =>
        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(TestDatabaseFixture.ConnectionString);

    [Test]
    public async Task ChangeStatus_BlockActiveStudent_ShouldRevokeSessionAndRefuseLogin_AndRecordAudit()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var studentSession = await SessionTestData.CreateAsync(Factory, student.Id);
        var beforeBlock = await SendAsync(HttpMethod.Get, "/api/auth/me", studentSession.RawToken);
        Assert.That(beforeBlock.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the student's session works before the block");

        // Act
        var response = await SendAsync(HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });
        var afterBlock = await SendAsync(HttpMethod.Get, "/api/auth/me", studentSession.RawToken);
        var login = await Client.PostAsJsonAsync("/api/auth/login", new { Email = student.Email, Password });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.Status, Is.EqualTo(AccountStatus.Blocked));
        Assert.That((await SessionTestData.GetAsync(Factory, studentSession.Session.Id))!.RevokedAt, Is.Not.Null);
        Assert.That(afterBlock.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));

        var record = (await AuditTestData.RowsAsync(student.Id, StatusChangedEvent)).Single();
        Assert.That(record.Outcome, Is.EqualTo("Success"));
        Assert.That(record.ActorId, Is.EqualTo(admin.Id));
        Assert.That(record.Raw, Does.Contain("blocked").And.Not.Contain(studentSession.RawToken));
    }

    [Test]
    public async Task ChangeStatus_ArchiveStudentWithTwoSessions_ShouldRevokeBothSessions()
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var first = await SessionTestData.CreateAsync(Factory, student.Id);
        var second = await SessionTestData.CreateAsync(Factory, student.Id);

        // Act
        var response = await SendAsync(HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "archived" });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await SessionTestData.GetAsync(Factory, first.Session.Id))!.RevokedAt, Is.Not.Null);
        Assert.That((await SessionTestData.GetAsync(Factory, second.Session.Id))!.RevokedAt, Is.Not.Null);
    }

    [Test]
    public async Task ChangeStatus_LimitExceeded_ShouldReturn429_AndChangeNothing()
    {
        // SEC-04: the limit sits on PUT /api/admin/accounts/{id}/status; a refused request never reaches the handler.
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        using var limited = HostWithStatusChangeLimit(permitLimit: 2);
        using var client = limited.CreateCsrfClient();

        // Act
        var first = await SendAsync(client, HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });
        var second = await SendAsync(client, HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "ACTIVE" });
        var refused = await SendAsync(client, HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });

        // Assert
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(refused.Headers.RetryAfter?.Delta, Is.Not.Null);
        Assert.That(await refused.Content.ReadAsStringAsync(), Does.Contain("rate_limited"));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.Status, Is.EqualTo(AccountStatus.Active));
        Assert.That(await AuditTestData.RowsAsync(student.Id, StatusChangedEvent), Has.Count.EqualTo(2),
            "only the two permitted changes are recorded");
    }

    // failurePoint 0: the writer refuses before it writes anything.
    // failurePoint 1: the row is written inside the transaction, then the writer reports it unavailable.
    // failurePoint 2: the row is written inside the transaction, then the database fails.
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    public async Task ChangeStatus_AuditWriterFails_ShouldReturn503_AndRollBackStatusSessionsAndAuditRow(int failurePoint)
    {
        // Arrange
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var studentSession = await SessionTestData.CreateAsync(Factory, student.Id);
        var observations = new List<AuditWriteObservation>();
        using var failing = HostWithFailingStatusAudit(failurePoint, observations);
        using var client = failing.CreateCsrfClient();

        // Act
        var response = await SendAsync(client, HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });
        var sessionAfter = await SendAsync(HttpMethod.Get, "/api/auth/me", studentSession.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.Status, Is.EqualTo(AccountStatus.Active));
        Assert.That((await SessionTestData.GetAsync(Factory, studentSession.Session.Id))!.RevokedAt, Is.Null);
        Assert.That(await AuditTestData.RowsAsync(student.Id, StatusChangedEvent), Is.Empty);
        Assert.That(sessionAfter.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        // The rollback only means something if the audit row existed inside the transaction first.
        if (failurePoint == 0)
            Assert.That(observations, Is.Empty);
        else
            Assert.That(observations, Is.EqualTo(new[] { new AuditWriteObservation(Recorded: true, RowsInTransaction: 1) }));
    }

    [Test]
    [Category("US-14")]
    public async Task ChangeStatus_IdleSessionRevokedDuringTheBlock_ShouldReturn503_AndRollBackEverything()
    {
        // Arrange
        // The student has an idle session (past the 45-minute activity timeout) and a fresh one.
        var (admin, student) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var idle = await SessionTestData.CreateAsync(Factory, student.Id);
        var fresh = await SessionTestData.CreateAsync(Factory, student.Id);
        await SessionTestData.SetLastActivityAsync(Factory, idle.Session.Id, DateTimeOffset.UtcNow.AddMinutes(-46));

        // RevokeAllForUser has read both sessions and is about to write them. Right then a request with the idle
        // session arrives: ValidateAsync revokes it lazily and commits on its own connection. The UPDATE of
        // RevokeAllForUser then finds RevokedAt changed (it is the concurrency token) and changes 0 rows.
        var raced = 0;
        ValidateSession? validatedDuringTheRace = null;
        var interceptor = new Mock<SaveChangesInterceptor> { CallBase = true };
        interceptor
            .Setup(i => i.SavingChangesAsync(
                It.IsAny<DbContextEventData>(), It.IsAny<InterceptionResult<int>>(), It.IsAny<CancellationToken>()))
            .Returns((DbContextEventData data, InterceptionResult<int> result, CancellationToken ct) =>
                RaceAsync(data, result, ct));

        async ValueTask<InterceptionResult<int>> RaceAsync(
            DbContextEventData data, InterceptionResult<int> result, CancellationToken ct)
        {
            var revokesTheStudent = data.Context!.ChangeTracker.Entries<Session>().Any(entry =>
                entry.Entity.UserId == student.Id && entry.Property(session => session.RevokedAt).IsModified);
            if (!revokesTheStudent || Interlocked.Exchange(ref raced, 1) == 1)
                return result;

            // The base Factory has no interceptor, so this is an ordinary, separate request.
            using var scope = Factory.Services.CreateScope();
            validatedDuringTheRace = await scope.ServiceProvider.GetRequiredService<ISessionManager>()
                .ValidateAsync(idle.RawToken, ct);
            return result;
        }

        using var racing = Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<PlatformIdentityDbContext>>();
            services.AddDbContext<PlatformIdentityDbContext>(options =>
                options.UseNpgsql(TestDatabaseFixture.ConnectionString).AddInterceptors(interceptor.Object));
        }));
        using var client = racing.CreateCsrfClient();

        // Act
        var response = await SendAsync(client, HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });

        // Assert
        // Fail-closed: 503, and the block, the revocation of the fresh session and the Audit row are rolled back.
        Assert.That(raced, Is.EqualTo(1), "the inactivity revocation must race with RevokeAllForUser");
        Assert.That(validatedDuringTheRace, Is.Null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Contain("unavailable"));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.Status, Is.EqualTo(AccountStatus.Active));
        Assert.That(await AuditTestData.RowsAsync(student.Id, StatusChangedEvent), Is.Empty);
        Assert.That((await SessionTestData.GetAsync(Factory, idle.Session.Id))!.RevokedAt, Is.Not.Null, "committed by the racing request");
        Assert.That((await SessionTestData.GetAsync(Factory, fresh.Session.Id))!.RevokedAt, Is.Null);

        // The administrator can simply repeat the request: nothing races now, so the block goes through.
        var retry = await SendAsync(HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken, new { status = "BLOCKED" });
        Assert.That(retry.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await UserTestData.GetAsync(Factory, student.Id))!.Status, Is.EqualTo(AccountStatus.Blocked));
        Assert.That((await SessionTestData.GetAsync(Factory, fresh.Session.Id))!.RevokedAt, Is.Not.Null);
    }

    [Test]
    public async Task ChangeStatus_CallerIsStudent_ShouldReturn403_AndChangeNothing_AndAuditTheDenial()
    {
        // Arrange
        var (_, student) = await ArrangeAdminAndStudentAsync();
        var other = await UserTestData.AddAsync(Factory, "other@example.com", Password);
        var studentSession = await SessionTestData.CreateAsync(Factory, student.Id);
        using var audited = HostWithRealTrustedAuditWriter();
        using var client = audited.CreateCsrfClient();

        // Act
        var response = await SendAsync(client, HttpMethod.Put, StatusUrl(other.Id), studentSession.RawToken, new { status = "BLOCKED" });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await UserTestData.GetAsync(Factory, other.Id))!.Status, Is.EqualTo(AccountStatus.Active));

        // ACC-05: the central Access middleware denies a non-administrator before the handler runs, so the
        // denial is recorded as access.denied for the caller; ChangeAccountStatus never starts and writes no
        // account.status.changed row (its own Denied record stays the second line, see ChangeAccountStatusTests).
        Assert.That(await AuditTestData.RowsAsync(other.Id, StatusChangedEvent), Is.Empty);
        var denial = (await AuditTestData.ActorRowsAsync(student.Id, "access.denied")).Single();
        Assert.That(denial.Outcome, Is.EqualTo("Denied"));
        Assert.That(denial.Raw, Does.Contain("account.status.change"));
    }

    [Test]
    public async Task Me_SessionOfBlockedAccountWithoutRevocation_ShouldReturn401()
    {
        // Defense in depth: even a session row that exists for a blocked account (created without the issuing
        // check) is refused on use. Issuing such a session is refused too, see the tests below.
        // Arrange
        var user = await UserTestData.AddAsync(Factory, "raced@example.com", Password, AccountStatus.Blocked);
        var session = await SessionTestData.CreateAsync(Factory, user.Id);

        // Act
        var response = await SendAsync(HttpMethod.Get, "/api/auth/me", session.RawToken);

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task CreateSession_ActiveAccount_ShouldStoreSessionThatWorks()
    {
        // Arrange
        var student = await UserTestData.AddAsync(Factory, "active@example.com", Password);

        // Act
        var issued = await IssueSessionAsync(student.Id);
        var response = await SendAsync(HttpMethod.Get, "/api/auth/me", issued?.Token ?? string.Empty);

        // Assert
        Assert.That(issued, Is.Not.Null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task CreateSession_LoginStartedBeforeTheBlock_ShouldThrow_AndStoreNothingReactivationCouldRevive()
    {
        // The status change holds the account lock (as ChangeAccountStatus does) while a login that already
        // passed its status check tries to store a session. The login waits; once the block commits it must
        // see Blocked and store nothing, so there is no token a later reactivation could bring back to life.
        // Arrange
        var student = await UserTestData.AddAsync(Factory, "racer@example.com", Password);
        await using var unitOfWork = await GetService<IAccountStatusStore>().BeginAsync();
        var account = await unitOfWork.FindForUpdateAsync(student.Id);
        await unitOfWork.ApplyAsync(account!, AccountStatus.Blocked);

        // Act
        var login = IssueSessionAsync(student.Id);
        await Task.Delay(500);
        var waitedForTheLock = !login.IsCompleted;
        await unitOfWork.CommitAsync();
        Exception? outcome = null;
        try { await login; }
        catch (Exception exception) { outcome = exception; }
        var sessionsAfterBlock = await SessionTestData.GetForUserAsync(Factory, student.Id);
        await UserTestData.SetStatusAsync(Factory, student.Id, AccountStatus.Active);
        var sessionsAfterReactivation = await SessionTestData.GetForUserAsync(Factory, student.Id);

        // Assert
        Assert.That(waitedForTheLock, Is.True, "the login must wait for the status change that holds the lock");
        Assert.That(outcome, Is.InstanceOf<AccountNotActiveException>());
        Assert.That(sessionsAfterBlock, Is.Empty);
        Assert.That(sessionsAfterReactivation, Is.Empty, "nothing is left that reactivation could revive");
    }

    [Test]
    public async Task ChangeStatus_BlockRacesWithLogins_ShouldLeaveNoTokenThatWorksAfterReactivation()
    {
        // Arrange
        var (admin, _) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var outcomes = new List<RaceOutcome>();

        // Act
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var student = await UserTestData.AddAsync(Factory, $"racer{attempt}@example.com", Password);

            var login = Task.Run(async () =>
            {
                try { return (await IssueSessionAsync(student.Id))?.Token; }
                catch (AccountNotActiveException) { return null; }
            });
            var block = Task.Run(() => SendAsync(HttpMethod.Put, StatusUrl(student.Id), adminSession.RawToken,
                new { status = "BLOCKED" }));

            await Task.WhenAll(login, block);
            var token = await login;
            await UserTestData.SetStatusAsync(Factory, student.Id, AccountStatus.Active);

            HttpStatusCode? tokenStatus = token is null
                ? null
                : (await SendAsync(HttpMethod.Get, "/api/auth/me", token)).StatusCode;
            outcomes.Add(new RaceOutcome(attempt, (await block).StatusCode, tokenStatus));
        }

        // Assert
        // Whichever came first: either the block revoked the new session or the login was refused.
        foreach (var outcome in outcomes)
        {
            Assert.That(outcome.BlockStatus, Is.EqualTo(HttpStatusCode.OK), $"attempt {outcome.Attempt}: the block failed");
            if (outcome.TokenStatus is not null)
                Assert.That(outcome.TokenStatus, Is.EqualTo(HttpStatusCode.Unauthorized),
                    $"attempt {outcome.Attempt}: a token outlived the block");
        }
    }

    [Test]
    public async Task ChangeStatus_UnknownAccount_ShouldReturn404_AndRecordOnlyTheFailure()
    {
        // Arrange
        var (admin, _) = await ArrangeAdminAndStudentAsync();
        var adminSession = await SessionTestData.CreateAsync(Factory, admin.Id);
        var unknown = Guid.NewGuid();

        // Act
        var response = await SendAsync(HttpMethod.Put, StatusUrl(unknown), adminSession.RawToken, new { status = "BLOCKED" });

        // Assert
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That((await AuditTestData.RowsAsync(unknown, StatusChangedEvent)).Single().Outcome, Is.EqualTo("Failure"));
    }

    #region Host variants
    // SEC-04: a lower limit for this class's rate-limit test only; the shared host keeps the configured one.
    private static WebApplicationFactory<Program> HostWithStatusChangeLimit(int permitLimit) =>
        Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:AccountStatusChange:PermitLimit", permitLimit.ToString());
            builder.UseSetting("RateLimiting:AccountStatusChange:WindowSeconds", "60");
        });

    // #113: the shared factory replaces ITrustedAuditWriter with a writer that stores nothing. A test that reads
    // the real access.denied row restores the real writer; ConnectionStrings:Audit is the test database.
    private static WebApplicationFactory<Program> HostWithRealTrustedAuditWriter() =>
        Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITrustedAuditWriter>();
            services.AddScoped<ITrustedAuditWriter>(provider => provider.GetRequiredService<AuditWriter>());
        }));

    private static WebApplicationFactory<Program> HostWithFailingStatusAudit(
        int failurePoint, List<AuditWriteObservation> observations)
    {
        var writer = new Mock<ITransactionalAuditWriter>();
        writer.Setup(w => w.WriteAsync(
                It.IsAny<AuditEventDraft>(), It.IsAny<AuditContext>(), It.IsAny<DbTransaction>(), It.IsAny<CancellationToken>()))
            .Returns((AuditEventDraft draft, AuditContext context, DbTransaction transaction, CancellationToken ct) =>
                WriteThenFailAsync(failurePoint, draft, context, transaction, observations, ct));

        return Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ITransactionalAuditWriter>();
            services.AddSingleton(writer.Object);
        }));
    }

    // The real writer does the write, so the row really is inside the transaction when the failure comes.
    private static async ValueTask<AuditWriteResult> WriteThenFailAsync(
        int failurePoint, AuditEventDraft draft, AuditContext context, DbTransaction transaction,
        List<AuditWriteObservation> observations, CancellationToken ct)
    {
        if (failurePoint == 0)
            return AuditWriteResult.Unavailable();

        var result = await new PostgresTransactionalAuditWriter(TimeProvider.System)
            .WriteAsync(draft, context, transaction, ct);

        await using var check = transaction.Connection!.CreateCommand();
        check.Transaction = transaction;
        check.CommandText = "SELECT count(*) FROM audit.audit_events WHERE resource_id = @target";
        var target = check.CreateParameter();
        target.ParameterName = "target";
        target.Value = draft.Resource!.Id;
        check.Parameters.Add(target);
        var rowsInTransaction = Convert.ToInt64(await check.ExecuteScalarAsync(ct));
        observations.Add(new AuditWriteObservation(result.IsRecorded, rowsInTransaction));

        if (failurePoint == 2)
        {
            await using var failure = transaction.Connection.CreateCommand();
            failure.Transaction = transaction;
            failure.CommandText = "SELECT 1 / 0";
            await failure.ExecuteNonQueryAsync(ct);
        }

        return AuditWriteResult.Unavailable();
    }
    #endregion

    #region Helper methods
    private sealed record AuditWriteObservation(bool Recorded, long RowsInTransaction);

    private sealed record RaceOutcome(int Attempt, HttpStatusCode BlockStatus, HttpStatusCode? TokenStatus);

    // Every GetService call opens its own scope, so each call has its own DbContext and connection, like a
    // separate login request. The base [TearDown] disposes the scopes.
    private static Task<IssuedSession?> IssueSessionAsync(Guid accountId) =>
        GetService<ISessionCreator>().CreateAsync(accountId, AuthLevel.Active);

    private static string StatusUrl(Guid accountId) => $"/api/admin/accounts/{accountId}/status";

    private static async Task<(UserAccount Admin, UserAccount Student)> ArrangeAdminAndStudentAsync()
    {
        var admin = await UserTestData.AddAdministratorAsync(Factory, AdminId, "admin@example.com");
        var student = await UserTestData.AddAsync(Factory, "student@example.com", Password);
        return (admin, student);
    }

    private static Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, string token, object? body = null) =>
        SendAsync(Client, method, url, token, body);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client, HttpMethod method, string url, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }
    #endregion
}
