using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Domain.Enums;
using Platform.Api.Contracts.Identity;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Courses;
using Platform.Membership.Tests.Testing;
using Npgsql;
using Platform.Identity.Services.Csrf;
using Team21.Acc.Core.Courses;
namespace Platform.Membership.Tests.Delegations;
// ACC-07-6: endpoint-i za delegacije kroz celu aplikaciju (Access middleware + servis).
// Review #441 (Tim 3), tačka 1: pozivalac je iz prave sesije, isti za Access i za handler,
// i u Development-u i van njega (kao ACC-02 na main-u, MembershipEndpointAuthorizationTests).
[TestFixture]
public sealed class DelegationEndpointTests
{
    private static readonly Guid Course = DevelopmentCourses.SecurityLab;
    private static readonly Guid Teacher = Guid.Parse("44444444-4444-4444-4444-444444444444");
    private static readonly Guid OtherTeacher = Guid.Parse("55555555-5555-5555-5555-555555555555");
    private static readonly Guid Assistant = Guid.Parse("66666666-6666-6666-6666-666666666666");
    private static readonly Guid Student = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private InMemoryMembershipStore members = null!;
    private InMemoryDelegationStore delegations = null!;
    private readonly List<IDisposable> disposables = [];
    [TearDown]
    public void DisposeFactories()
    {
        foreach (var disposable in disposables)
        {
            disposable.Dispose();
        }
        disposables.Clear();
    }
    [SetUp]
    public void Seed()
    {
        members = new InMemoryMembershipStore();
        members.Seed(Course, Teacher, MemberRole.Teacher);
        members.Seed(Course, Assistant, MemberRole.Assistant);
        members.Seed(Course, Student, MemberRole.Student);
        members.Seed(DevelopmentCourses.OtherCourse, OtherTeacher, MemberRole.Teacher);
        delegations = new InMemoryDelegationStore();
    }
    [TestCase("Development")]
    [TestCase("Production")]
    public async Task Unauthenticated_request_returns_401(string environment)
    {
        using var client = await ClientAsync(callerId: null, environment);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Session_waiting_for_MFA_cannot_grant()
    {
        using var client = await ClientAsync(Teacher, level: AuthLevel.MfaPending);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Student_and_assistant_cannot_grant()
    {
        using var student = await ClientAsync(Student);
        using var assistant = await ClientAsync(Assistant);
        var byStudent = await student.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        var byAssistant = await assistant.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(byStudent.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(byAssistant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(delegations.All, Is.Empty);
    }
    // Ranije su handler-i van Development-a dobijali null iz baznog resolvera (review #441, tačka 1).
    [TestCase("Development")]
    [TestCase("Production")]
    public async Task Teacher_grants_lists_and_revokes_with_a_real_session(string environment)
    {
        using var client = await ClientAsync(Teacher, environment);
        var granted = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(granted.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        using var json = JsonDocument.Parse(await granted.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("granteeId").GetGuid(), Is.EqualTo(Assistant));
        Assert.That(json.RootElement.GetProperty("action").GetString(), Is.EqualTo("audit.events.read"));
        Assert.That(json.RootElement.GetProperty("state").GetString(), Is.EqualTo("Active"));
        var delegation = delegations.All.Single();
        // Akter je iz sesije koju je proverio Access, ne iz tela zahteva.
        Assert.That(delegation.GrantedBy, Is.EqualTo(Teacher));
        var list = await client.GetAsync(Url());
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var revoked = await client.PostAsync($"{Url()}/{delegation.Id}/revoke", null);
        Assert.That(revoked.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(delegations.All.Single().RevokedBy, Is.EqualTo(Teacher));
    }
    [Test]
    public async Task Same_action_twice_for_the_same_assistant_returns_409()
    {
        using var client = await ClientAsync(Teacher);
        var first = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        var second = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
        using var json = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo("delegation_already_active"));
        Assert.That(delegations.All, Has.Count.EqualTo(1));
    }
    // Review #441 (Tim 3), tačka 2: dodela kroz pravi Team21CourseReader iz Program.cs (ACC-01).
    // Zamenjuje se samo izvor Tima 21 (ICourseEnrollmentPolicy), a ne naš ICourseReader.
    // null = izvor kurseva ne odgovara (pad baze), pa dodela mora biti 503, a ne 404.
    [TestCase(CourseEnrollmentDecision.Open, HttpStatusCode.Created)]
    [TestCase(CourseEnrollmentDecision.Archived, HttpStatusCode.Conflict)]
    [TestCase(CourseEnrollmentDecision.NotFound, HttpStatusCode.NotFound)]
    [TestCase(null, HttpStatusCode.ServiceUnavailable)]
    public async Task Grant_follows_the_ACC01_course_state(CourseEnrollmentDecision? decision, HttpStatusCode expected)
    {
        using var client = await ClientAsync(Teacher, courseSource: new FixedCourseSource(decision));
        var response = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(response.StatusCode, Is.EqualTo(expected));
        Assert.That(delegations.All, Has.Count.EqualTo(expected == HttpStatusCode.Created ? 1 : 0));
    }
    // Review #441 (Tim 3): HTTP ishod bez ConnectionStrings:Membership (test host ga postavlja na "").
    // Provera prava prolazi (članstvo je u memoriji), a pravo skladište delegacija nema bazu:
    // posle autorizacije to je 503, a ne 500 i ne izuzetak.
    [Test]
    public async Task Without_a_connection_string_delegations_return_503_after_authorization()
    {
        using var client = await ClientAsync(Teacher, realDelegationStore: true);
        var list = await client.GetAsync(Url());
        var grant = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        var revoke = await client.PostAsync($"{Url()}/{Guid.NewGuid()}/revoke", null);
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
        Assert.That(revoke.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
    }
    // Ako baza ne radi već tokom provere prava (politika čita članstvo), Access odbija generičkim 403:
    // ne otkriva da li je razlog nedostatak prava ili pad baze (fail-closed, ACC-05).
    [Test]
    public async Task Without_a_connection_string_authorization_fails_closed_with_403()
    {
        using var client = await ClientAsync(Teacher, realDelegationStore: true, realMembershipStore: true);
        var list = await client.GetAsync(Url());
        var grant = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task Action_that_cannot_be_delegated_returns_400()
    {
        using var client = await ClientAsync(Teacher);
        var response = await client.PostAsJsonAsync(Url(), GrantBody("course.member.enroll"));
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(delegations.All, Is.Empty);
    }
    [Test]
    public async Task Teacher_of_another_course_cannot_read_or_grant()
    {
        using var client = await ClientAsync(OtherTeacher);
        var list = await client.GetAsync(Url());
        var grant = await client.PostAsJsonAsync(Url(), GrantBody("audit.events.read"));
        Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(grant.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }
    [Test]
    public async Task Teacher_revokes_once_then_gets_409()
    {
        var delegation = TestDelegations.Grant(
        Course,
        Assistant,
        "lab.read",
        Teacher,
        DateTimeOffset.UtcNow.AddMinutes(-1),
        DateTimeOffset.UtcNow.AddDays(1));
        delegations.Seed(delegation);
        using var client = await ClientAsync(Teacher);
        var first = await client.PostAsync($"{Url()}/{delegation.Id}/revoke", null);
        var second = await client.PostAsync($"{Url()}/{delegation.Id}/revoke", null);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.Conflict));
    }
    [Test]
    public async Task Unknown_delegation_returns_404()
    {
        using var client = await ClientAsync(Teacher);
        var response = await client.PostAsync($"{Url()}/{Guid.NewGuid()}/revoke", null);
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }
    [Test]
    public async Task Teacher_lists_delegations_of_the_course()
    {
        delegations.Seed(TestDelegations.Grant(
        Course,
        Assistant,
        "lab.read",
        Teacher,
        DateTimeOffset.UtcNow.AddMinutes(-1),
        DateTimeOffset.UtcNow.AddDays(1)));
        using var client = await ClientAsync(Teacher);
        var response = await client.GetAsync(Url());
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("delegations").GetArrayLength(), Is.EqualTo(1));
    }
    private static string Url() => $"/api/courses/{Course}/delegations";
    private static object GrantBody(string action) => new
    {
        granteeId = Assistant,
        action,
        expiresAt = DateTimeOffset.UtcNow.AddDays(7)
    };
    // Klijent sa kolačićem sesije i CSRF tokenom (isti tok kao ACC-02 test na main-u). Bez pozivaoca nema kolačića.
    private async Task<HttpClient> ClientAsync(
        Guid? callerId,
        string environment = "Development",
        AuthLevel level = AuthLevel.Active,
        ICourseEnrollmentPolicy? courseSource = null,
        bool realDelegationStore = false,
        bool realMembershipStore = false)
    {
        var factory = new ApiFactory(
            environment, callerId, level, members, delegations, courseSource, realDelegationStore, realMembershipStore);
        disposables.Add(factory);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        if (callerId is null)
        {
            return client;
        }
        var sessionCookie = $"{SessionCookie.Name}={factory.SessionToken}";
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
    // Posle spajanja main-a Program.cs u svim okruženjima koristi Team21CourseReader (ACC-01).
    // Ovaj test proverava ACC-07, pa kurs daje fiksni čitač (kao MembershipEndpointAuthorizationTests).
    private sealed class FixtureCourseReader : ICourseReader
    {
        public ValueTask<ReadResult<CourseInfo>> FindAsync(Guid courseId, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<ReadResult<CourseInfo>>(cancellationToken);
            return ValueTask.FromResult(courseId == Course || courseId == DevelopmentCourses.OtherCourse
                ? ReadResult<CourseInfo>.Found(new CourseInfo(courseId, IsArchived: false))
                : ReadResult<CourseInfo>.NotFound);
        }
    }
    // Odgovor izvora kurseva Tima 21 (ACC-01). null: izvor baca grešku nedostupne baze, kao pravi kad baza ne radi.
    private sealed class FixedCourseSource(CourseEnrollmentDecision? decision) : ICourseEnrollmentPolicy
    {
        public Task<CourseEnrollmentDecision> CheckAsync(Guid courseId, CancellationToken cancellationToken = default) =>
            decision is { } answer
                ? Task.FromResult(answer)
                : Task.FromException<CourseEnrollmentDecision>(
                    new NpgsqlException("courses database is down", new IOException("connection reset")));
    }
    private sealed class FixtureSessions(string token, ValidateSession session) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string candidate, CancellationToken ct = default) =>
            ct.IsCancellationRequested
                ? Task.FromCanceled<ValidateSession?>(ct)
                : Task.FromResult<ValidateSession?>(candidate == token ? session : null);
        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);
        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);
        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>([]);
    }
    private sealed class ApiFactory(
    string environment,
    Guid? callerId,
    AuthLevel level,
    InMemoryMembershipStore members,
    InMemoryDelegationStore delegations,
    ICourseEnrollmentPolicy? courseSource = null,
    bool realDelegationStore = false,
    bool realMembershipStore = false) : WebApplicationFactory<Program>
    {
        public string SessionToken { get; } = Guid.NewGuid().ToString("N");
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Membership"] = ""
            }));
            builder.ConfigureTestServices(services =>
            {
                // real*Store: ostaje pravo EF skladište iz AddMembership, nad praznim connection string-om.
                if (!realMembershipStore)
                {
                    services.RemoveAll<IMembershipStore>();
                    services.AddSingleton<IMembershipStore>(members);
                }
                if (!realDelegationStore)
                {
                    services.RemoveAll<IDelegationStore>();
                    services.AddSingleton<IDelegationStore>(delegations);
                }
                if (courseSource is null)
                {
                    services.Replace(ServiceDescriptor.Scoped<ICourseReader, FixtureCourseReader>());
                }
                else
                {
                    // Ostaje pravi Team21CourseReader; menja se samo izvor Tima 21 ispod njega.
                    services.Replace(ServiceDescriptor.Scoped<ICourseEnrollmentPolicy>(_ => courseSource));
                }
                if (callerId is { } userId)
                {
                    // Prava sesija za Access (SessionBound) i za handler (IIdentityContext).
                    var session = new ValidateSession(Guid.NewGuid(), userId, level);
                    services.Replace(ServiceDescriptor.Singleton<ISessionManager>(
                        new FixtureSessions(SessionToken, session)));
                }
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(
                new FakeAccountStatusReader().With(Assistant, AccountState.Active));
            });
        }
    }
}
