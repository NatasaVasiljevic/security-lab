using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Api.Contracts.Identity;
using Platform.Api.Modules.Audit;
using Platform.Audit.Composition;
using Platform.Audit.Contracts;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Csrf;
using Platform.Identity.Services.Sessions;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.AccessControl;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Infrastructure.Delegations;
using Platform.Membership.Infrastructure.Persistence;
using Platform.Membership.Tests.Testing;
using Testcontainers.PostgreSql;

namespace Platform.Membership.Tests.Delegations;

/// <summary>
/// Review #441 (Tim 3), tačka 3: delegacija audit.events.read kroz pravu AUD-06 rutu na zajedničkom
/// kandidatu (#441 + S-15 #450 + S-14 ruta), van Development-a i na pravoj PostgreSQL bazi:
/// prava sesija, pravi Access i politika Tima 12, pravo ACC-07 skladište i audit u istoj bazi.
/// Asistent dobija audit podatke dok delegacija važi, pristup prestaje posle opoziva i posle isteka,
/// a dodela, opoziv i istek su zabeleženi u auditu (i vidljivi nastavniku kroz isti API).
/// Lažni su samo izvor sesija, kurs (ACC-01) i status naloga (Identity), kao u DelegationEndpointTests.
/// </summary>
[TestFixture]
[Category("Integration")]
[NonParallelizable]
public sealed class DelegatedAuditReadHttpTests
{
    private static readonly Guid Course = DevelopmentCourses.SecurityLab;
    private static readonly Guid Teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid Assistant = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Outsider = Guid.Parse("77777777-7777-7777-7777-777777777777");

    private const string TeacherToken = "acc07-aud06-teacher";
    private const string AssistantToken = "acc07-aud06-assistant";
    private const string OutsiderToken = "acc07-aud06-outsider";

    private readonly PostgreSqlContainer database = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("acc07_aud06")
        .WithUsername("acc07_aud06")
        .WithPassword(Guid.NewGuid().ToString("N"))
        .Build();

    [OneTimeSetUp]
    public async Task StartDatabase()
    {
        await database.StartAsync();

        // Iste migracije kao u produkciji: Membership (EF) i Audit (Tim 12), u istoj bazi.
        var contexts = new TestContextFactory(database.GetConnectionString());
        await using (var db = contexts.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        await AuditPersistenceExtensions.MigrateAuditDatabaseAsync(database.GetConnectionString());

        // ACC-03 nema vlasnika: nastavnik i asistent kursa se upisuju kroz pravo ACC-02 skladište.
        // Kurs nije u bazi ACC-01, pa lock kaže da je otvoren (kao MembershipPostgresTests).
        var members = new EfMembershipStore(
            contexts, new PostgresTransactionalAuditWriter(TimeProvider.System), new OpenFixtureCourse());
        var setup = new AuditContext(AuditActor.ForUser(Teacher), "acc07-aud06-setup");
        var now = DateTimeOffset.UtcNow;
        Assert.That(
            await members.AddAsync(CourseMember.Enroll(Course, Teacher, MemberRole.Teacher, Teacher, now).Value!, setup),
            Is.EqualTo(AddMemberResult.Added));
        Assert.That(
            await members.AddAsync(CourseMember.Enroll(Course, Assistant, MemberRole.Assistant, Teacher, now).Value!, setup),
            Is.EqualTo(AddMemberResult.Added));
    }

    [OneTimeTearDown]
    public async Task StopDatabase() => await database.DisposeAsync();

    [Test]
    public async Task Assistant_reads_course_audit_only_while_the_delegation_is_valid()
    {
        // Sat provere pristupa (StoreMembershipReader) i posla za istek: pravo vreme + pomak koji test menja.
        var clock = new ShiftedTimeProvider();
        await using var api = new AuditApiFactory(database.GetConnectionString(), clock);
        using var teacher = await ClientAsync(api, TeacherToken, withCsrf: true);
        using var assistant = await ClientAsync(api, AssistantToken, withCsrf: false);
        using var outsider = await ClientAsync(api, OutsiderToken, withCsrf: false);

        // 0. Bez delegacije asistent ne čita audit kursa, kao ni nalog van kursa.
        Assert.That(await StatusAsync(assistant), Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(await StatusAsync(outsider), Is.EqualTo(HttpStatusCode.Forbidden));

        // 1. Dodela: asistent dobija audit podatke kursa, među njima i zapis same dodele.
        var revoked = await GrantAsync(teacher, DateTimeOffset.UtcNow.AddDays(7));
        Assert.That(await EventTypesAsync(assistant), Does.Contain(AuditEventTypes.CourseDelegationGranted));

        // 2. Opoziv: već sledeći zahtev asistenta se odbija.
        using (var revoke = await teacher.PostAsync(DelegationsUrl() + $"/{revoked:D}/revoke", null))
        {
            Assert.That(revoke.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        }

        Assert.That(await StatusAsync(assistant), Is.EqualTo(HttpStatusCode.Forbidden));

        // 3. Nova dodela do sutra važi, a posle isteka pristup prestaje (bez opoziva i bez restarta).
        var expired = await GrantAsync(teacher, DateTimeOffset.UtcNow.AddDays(1));
        Assert.That(await StatusAsync(assistant), Is.EqualTo(HttpStatusCode.OK));
        clock.Shift = TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1);
        Assert.That(await StatusAsync(assistant), Is.EqualTo(HttpStatusCode.Forbidden));

        // 4. Promena je u auditu: posao za istek ga beleži tačno jednom (dva kruga), a nastavnik kroz
        // isti API vidi obe dodele, opoziv, istek i asistentove preglede (audit.events.viewed).
        var recorder = new DelegationExpiryRecorder(
            api.Services.GetRequiredService<IDelegationStore>(), clock, NullLogger<DelegationExpiryRecorder>.Instance);
        await recorder.RecordExpiredAsync(CancellationToken.None);
        await recorder.RecordExpiredAsync(CancellationToken.None);

        var history = await EventTypesAsync(teacher);
        Assert.That(history.Count(type => type == AuditEventTypes.CourseDelegationGranted), Is.EqualTo(2));
        Assert.That(history.Count(type => type == AuditEventTypes.CourseDelegationRevoked), Is.EqualTo(1));
        Assert.That(history.Count(type => type == AuditEventTypes.CourseDelegationExpired), Is.EqualTo(1));
        Assert.That(history, Does.Contain(AuditEventTypes.AuditEventsViewed));

        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationRevoked, revoked), Is.EqualTo(1));
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, revoked), Is.Zero);
        Assert.That(await AuditCountAsync(AuditEventTypes.CourseDelegationExpired, expired), Is.EqualTo(1));
    }

    // Isti host i ruta: odgovori adaptera za grešku kroz pravi pipeline (Access, sesija, S-15, S-07).
    [Test]
    public async Task Route_refuses_without_session_and_names_only_the_refused_filter()
    {
        await using var api = new AuditApiFactory(database.GetConnectionString(), new ShiftedTimeProvider());
        using var anonymous = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        using var teacher = await ClientAsync(api, TeacherToken, withCsrf: false);
        using var invalidSession = await ClientAsync(api, "invalid-aud06-session", withCsrf: false);

        // Bez sesije: generički 401 iz Access-a, bez ikakvih podataka.
        using (var response = await anonymous.GetAsync(CourseAuditEventsEndpoint.For(Course)))
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("items"));
        }

        using (var response = await invalidSession.GetAsync(CourseAuditEventsEndpoint.For(Course)))
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("items"));
        }

        // Neispravan filter (S-07 kroz S-15): 400 sa imenom polja i kodom, nikad sa vrednošću.
        using (var response = await teacher.GetAsync(CourseAuditEventsEndpoint.For(Course) + "?pageSize=999"))
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var error = json.RootElement.GetProperty("errors").EnumerateArray().Single();
            Assert.That(error.GetProperty("field").GetString(), Is.EqualTo("pageSize"));
            Assert.That(error.GetProperty("code").GetString(), Is.EqualTo("OutOfRange"));
            Assert.That(error.EnumerateObject().Count(), Is.EqualTo(2));
        }

        // Ponovljen filter: 400 tek posle Access odluke, bez čitanja audita.
        using (var response = await teacher.GetAsync(CourseAuditEventsEndpoint.For(Course) + "?type=a&type=b"))
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var error = json.RootElement.GetProperty("errors").EnumerateArray().Single();
            Assert.That(error.GetProperty("field").GetString(), Is.EqualTo("type"));
            Assert.That(error.GetProperty("code").GetString(), Is.EqualTo("InvalidFormat"));
        }
    }

    private static string DelegationsUrl() => $"/api/courses/{Course:D}/delegations";

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync(CourseAuditEventsEndpoint.For(Course));
        return response.StatusCode;
    }

    private static async Task<Guid> GrantAsync(HttpClient teacher, DateTimeOffset expiresAt)
    {
        using var response = await teacher.PostAsJsonAsync(DelegationsUrl(), new
        {
            granteeId = Assistant,
            action = "audit.events.read",
            expiresAt
        });
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static async Task<List<string>> EventTypesAsync(HttpClient client)
    {
        using var response = await client.GetAsync(CourseAuditEventsEndpoint.For(Course));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(response.Headers.CacheControl?.NoStore, Is.True);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("courseId").GetGuid(), Is.EqualTo(Course));
        return json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => item.GetProperty("eventType").GetString() ?? string.Empty)
            .ToList();
    }

    // Broji audit zapise date vrste za ovu delegaciju direktno u audit tabeli Tima 12.
    private async Task<long> AuditCountAsync(string eventType, Guid delegationId)
    {
        await using var connection = new NpgsqlConnection(database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM audit.audit_events "
            + "WHERE event_type = @type AND course_id = @course AND details->>'delegationId' = @id",
            connection);
        command.Parameters.AddWithValue("type", eventType);
        command.Parameters.AddWithValue("course", Course);
        command.Parameters.AddWithValue("id", delegationId.ToString("D"));
        return (long)(await command.ExecuteScalarAsync())!;
    }

    // Klijent sa kolačićem sesije; nastavnik dobija i CSRF token za POST (isti tok kao DelegationEndpointTests).
    private static async Task<HttpClient> ClientAsync(AuditApiFactory api, string token, bool withCsrf)
    {
        var client = api.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        var sessionCookie = $"{SessionCookie.Name}={token}";
        if (!withCsrf)
        {
            client.DefaultRequestHeaders.Add("Cookie", sessionCookie);
            return client;
        }

        using var csrfRequest = new HttpRequestMessage(HttpMethod.Get, "/api/auth/csrf");
        csrfRequest.Headers.Add("Cookie", sessionCookie);
        using var csrfResponse = await client.SendAsync(csrfRequest);
        Assert.That(csrfResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var csrf = await csrfResponse.Content.ReadFromJsonAsync<CsrfTokenResponse>();
        Assert.That(csrf?.Token, Is.Not.Null.And.Not.Empty);
        var csrfCookie = csrfResponse.Headers.GetValues("Set-Cookie")
            .Single(cookie => cookie.StartsWith(CsrfToken.CookieName + "=", StringComparison.Ordinal))
            .Split(';')[0];
        client.DefaultRequestHeaders.Add("Cookie", $"{sessionCookie}; {csrfCookie}");
        client.DefaultRequestHeaders.Add(CsrfToken.HeaderName, csrf!.Token);
        return client;
    }

    /// <summary>Production host na pravoj bazi; connection string-ovi idu kroz UseSetting (čitaju se pre Build-a).</summary>
    private sealed class AuditApiFactory(string connection, TimeProvider accessClock) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:Membership", connection);
            builder.UseSetting("ConnectionStrings:Audit", connection);
            builder.UseSetting("ConnectionStrings:Identity", "");
            builder.UseSetting("ConnectionStrings:LabVisibility", "");
            builder.UseSetting("Team21:DemoSeed:Enabled", "false");
            builder.UseSetting("Team21:SeedTeacherDemo", "false");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                services.Replace(ServiceDescriptor.Singleton<ISessionManager>(new FixtureSessions()));
                services.Replace(ServiceDescriptor.Scoped<ICourseReader, FixtureCourseReader>());
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(
                    new FakeAccountStatusReader().With(Assistant, AccountState.Active));

                // Pravi ACC-07 čitač za Access (kao van Development-a), samo sa satom koji test pomera.
                services.RemoveAll<IMembershipReader>();
                services.AddSingleton<IMembershipReader>(provider => new StoreMembershipReader(
                    provider.GetRequiredService<IMembershipStore>(),
                    provider.GetRequiredService<IDelegationStore>(),
                    accessClock));
            });
        }
    }

    /// <summary>Tri potpuno prijavljene sesije (bez MFA na čekanju); nepoznat token nije sesija.</summary>
    private sealed class FixtureSessions : ISessionManager
    {
        private readonly Dictionary<string, ValidateSession> sessions = new(StringComparer.Ordinal)
        {
            [TeacherToken] = new(Guid.NewGuid(), Teacher, AuthLevel.Active),
            [AssistantToken] = new(Guid.NewGuid(), Assistant, AuthLevel.Active),
            [OutsiderToken] = new(Guid.NewGuid(), Outsider, AuthLevel.Active)
        };

        public Task<ValidateSession?> ValidateAsync(string candidate, CancellationToken ct = default) =>
            ct.IsCancellationRequested
                ? Task.FromCanceled<ValidateSession?>(ct)
                : Task.FromResult<ValidateSession?>(sessions.TryGetValue(candidate, out var session) ? session : null);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>([]);
    }

    // Kurs je otvoren (ACC-01); ovaj test proverava ACC-07 i AUD-06, kao DelegationEndpointTests.
    private sealed class FixtureCourseReader : ICourseReader
    {
        public ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);
            return ValueTask.FromResult(courseId == Course
                ? ReadResult<CourseInfo>.Found(new CourseInfo(courseId, IsArchived: false))
                : ReadResult<CourseInfo>.NotFound);
        }
    }

    private sealed class OpenFixtureCourse : ICourseEnrollmentLock
    {
        public ValueTask<CourseEnrollmentLockResult> LockForEnrollmentAsync(
            Guid courseId, System.Data.Common.DbTransaction transaction, CancellationToken cancellationToken = default) =>
            cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled<CourseEnrollmentLockResult>(cancellationToken)
                : ValueTask.FromResult(CourseEnrollmentLockResult.Open);
    }

    /// <summary>Pravo vreme + pomak: dodela važi od svog GrantedAt, a test "preskače" do posle isteka.</summary>
    private sealed class ShiftedTimeProvider : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => TimeProvider.System.GetUtcNow() + Shift;
    }

    private sealed class TestContextFactory(string connectionString) : IDbContextFactory<MembershipDbContext>
    {
        public MembershipDbContext CreateDbContext() =>
            new(new DbContextOptionsBuilder<MembershipDbContext>()
                .UseNpgsql(connectionString, npgsql =>
                    npgsql.MigrationsHistoryTable("__EFMigrationsHistory", MembershipDbContext.Schema))
                .Options);
    }
}
