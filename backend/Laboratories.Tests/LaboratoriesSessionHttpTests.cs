using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Accounts;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Accounts;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.Identity.Testing;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;
using AccountStatus = Platform.Identity.Enums.AccountStatus;
using CourseRole = Platform.LabVisibility.Contracts.CourseRole;
using LabAccessDecision = Platform.Api.Modules.Laboratories.Application.IAccessDecision;
using LabIdentity = Platform.Api.Modules.Laboratories.Application.IIdentityContext;

namespace Laboratories.Tests;

// KT2: LAB rute sa PRAVOM IDN sesijom (kolacic + SessionCheckMiddleware + ACC-05), bez X-Test-User.
// Lazni su samo izvori podataka (sesije, nalozi, clanstvo, skladiste), kao u katalog i PRG-04 testovima.
[TestFixture]
public sealed class LaboratoriesSessionHttpTests
{
    private const string Path = "/api/laboratories/";
    private static readonly Guid Course = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Teacher = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Student = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid BlockedTeacher = Guid.Parse("55555555-5555-5555-5555-555555555555");

    [Test]
    public async Task WithoutSession_Returns401()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(Path);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task WithInvalidSession_Returns401()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(Request(HttpMethod.Get, "not-a-session"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task TestUserHeaderWithoutSession_DoesNotGrantAccess()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateClient();
        using var request = Request(HttpMethod.Post, session: null, CreateBody());
        request.Headers.Add("X-Test-User", $"{Teacher:D}:Teacher");

        using var response = await client.SendAsync(request);

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
            Assert.That(await factory.Laboratories.ListAsync(), Is.Empty);
        });
    }

    [Test]
    public async Task StudentWithSession_ListsLaboratories_Returns200()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(Request(HttpMethod.Get, "student"));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task StudentWithSession_CannotCreate_Returns403()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateCsrfClient();

        using var response = await client.SendAsync(Request(HttpMethod.Post, "student", CreateBody()));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(await factory.Laboratories.ListAsync(), Is.Empty);
        });
    }

    [Test]
    public async Task CourseTeacherWithSession_Creates_Returns201WithSessionUserAsAuthor()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateCsrfClient();

        using var response = await client.SendAsync(Request(HttpMethod.Post, "teacher", CreateBody()));

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        CreatedLab? created = await response.Content.ReadFromJsonAsync<CreatedLab>();
        Assert.Multiple(() =>
        {
            Assert.That(created!.CreatedBy, Is.EqualTo(Teacher), "autor dolazi iz sesije");
            Assert.That(created.CourseId, Is.EqualTo(Course));
        });
    }

    [Test]
    public async Task BlockedAccountWithSession_CannotCreate()
    {
        using var factory = new SessionHostFactory();
        using var client = factory.CreateCsrfClient();

        using var response = await client.SendAsync(Request(HttpMethod.Post, "blocked", CreateBody()));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.AnyOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden));
            Assert.That(await factory.Laboratories.ListAsync(), Is.Empty);
        });
    }

    // ---------- pomocno ----------

    private static object CreateBody() => new { title = "Kontrola pristupa", courseId = Course };

    private static HttpRequestMessage Request(HttpMethod method, string? session, object? body = null)
    {
        var request = new HttpRequestMessage(method, Path);
        if (session is not null)
        {
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={session}");
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    private sealed record CreatedLab(Guid Id, Guid CourseId, Guid CreatedBy);

    private sealed class SessionHostFactory : WebApplicationFactory<Program>
    {
        public InMemoryLaboratoryRepository Laboratories { get; } = new();
        public InMemoryCourseMembership Membership { get; } = new();

        public SessionHostFactory()
        {
            Membership.Set(Course, Teacher, CourseRole.Teacher);
            Membership.Set(Course, Student, CourseRole.Student);
            Membership.Set(Course, BlockedTeacher, CourseRole.Teacher);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            // Bez baze na racunaru (isto kao PRG-04 testovi).
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Identity"] = "",
                ["ConnectionStrings:Laboratories"] = "",
                ["ConnectionStrings:Authoring"] = "",
            }));
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                // Prava sesija umjesto fake-a (TestIdentitySetup ukljucuje fake za ostale testove).
                services.RemoveAll<LabIdentity>();
                services.AddScoped<LabIdentity, SessionLabIdentityContext>();
                services.RemoveAll<LabAccessDecision>();
                services.AddSingleton<LabAccessDecision, SessionAccessDecision>();

                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(new TestSessions());
                services.RemoveAll<IAccountStatusReader>();
                services.AddSingleton<IAccountStatusReader>(new TestAccounts());
                services.RemoveAll<ILaboratoryRepository>();
                services.AddSingleton<ILaboratoryRepository>(Laboratories);
                services.RemoveAll<ICourseMembership>();
                services.AddSingleton<ICourseMembership>(Membership);
                services.RemoveAll<ILabAccessAudit>();
                services.AddSingleton<ILabAccessAudit>(new TestLabAccessAudit());
            });
        }
    }

    // Kolacic -> korisnik. Sve ostalo je nevazeca sesija.
    private sealed class TestSessions : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)
        {
            Guid? user = token switch
            {
                "teacher" => Teacher,
                "student" => Student,
                "blocked" => BlockedTeacher,
                _ => null,
            };
            return Task.FromResult<ValidateSession?>(
                user is { } id ? new ValidateSession(Guid.NewGuid(), id, AuthLevel.Active) : null);
        }

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestAccounts : IAccountStatusReader
    {
        public Task<AccountSnapshot?> FindAsync(Guid accountId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AccountSnapshot?>(new AccountSnapshot(
                accountId, accountId == BlockedTeacher ? AccountStatus.Blocked : AccountStatus.Active));
    }
}