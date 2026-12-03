using System.Data.Common;
using Platform.Identity.Testing;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Platform.Audit.Contracts;
using AuditCorrelationContext = Platform.Audit.Contracts.ICorrelationContext;
using IdentitySessionOptions = Platform.Identity.Options.Sessions.SessionOptions;
using Platform.Api.Interfaces.Identity;
using Platform.Api.Middleware;
using Platform.Api.Modules.Team21.Integration;
using Platform.Api.Services.Identity;
using Platform.Identity.Entities;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Mfa;
using Platform.Identity.Persistence;
using Platform.Identity.Services.Audit;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Npgsql;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Core.Groups;
using Team21.Acc.Core.Groups.Dtos;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;
using Team21.Acc.Core.Interfaces;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Courses.Services;
using Team21.Acc.Infrastructure.Groups.Data;
using Team21.Acc.Core.Groups.Interfaces;
using Team21.Acc.Tests.Groups;
using Team21.Acc.Tests.Support;
using AccountStatus = Team21.Acc.Core.Groups.Visibility.AccountStatus;
using IAccountStatusReader = Team21.Acc.Core.Groups.Visibility.Interfaces.IAccountStatusReader;
using CourseRole = Team21.Acc.Core.Groups.Visibility.CourseRole;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Services.Sessions;

namespace Team21.Acc.Tests.Api;

public class SessionCurrentActorHostIntegrationTests
{
    private const string CoursesPath = "/api/courses";
    private SessionWorld _world = null!;
    private SessionHostFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public async Task SetUp()
    {
        _world = new SessionWorld();
        await _world.SeedAsync();
        _factory = new SessionHostFactory(_world);
        // Main's CSRF check (US-15) needs a token on POST/DELETE; the helper fetches one per session.
        _client = _factory.CreateCsrfClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            BaseAddress = new Uri("https://localhost")
        });
    }

    [TearDown]
    public void TearDown()
    {
        _client?.Dispose();
        _factory?.Dispose();
        _world?.Dispose();
    }

    [Test]
    public void HostRegistersExactlyOneScopedActorAndPreservesPlatformIdentity()
    {
        Assert.That(_factory.ActorRegistrations, Has.Length.EqualTo(1));
        Assert.That(_factory.IdentityRegistrations, Has.Length.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(_factory.ActorRegistrations[0].Lifetime, Is.EqualTo(ServiceLifetime.Scoped));
            Assert.That(_factory.ActorRegistrations[0].ImplementationType, Is.EqualTo(typeof(SessionCurrentActor)));
            Assert.That(_factory.IdentityRegistrations[0].Lifetime, Is.EqualTo(ServiceLifetime.Scoped));
            Assert.That(_factory.IdentityRegistrations[0].ImplementationType, Is.EqualTo(typeof(SessionIdentityContext)));
        });

        using var firstScope = _factory.Services.CreateScope();
        using var secondScope = _factory.Services.CreateScope();
        var actor = firstScope.ServiceProvider.GetRequiredService<ICurrentActor>();
        Assert.That(actor, Is.TypeOf<SessionCurrentActor>());
        Assert.That(firstScope.ServiceProvider.GetRequiredService<ICurrentActor>(), Is.SameAs(actor));
        Assert.That(secondScope.ServiceProvider.GetRequiredService<ICurrentActor>(), Is.Not.SameAs(actor));
        Assert.That(firstScope.ServiceProvider.GetRequiredService<IIdentityContext>(), Is.TypeOf<SessionIdentityContext>());
    }

    [TestCase("GET", "groups/")]
    [TestCase("POST", "groups/")]
    [TestCase("GET", "material-reference")]
    public async Task EveryTeam21EndpointRequiresSession(string method, string route)
    {
        var path = route == "material-reference"
            ? $"/api/materials/assignment/{_world.MaterialId}"
            : $"/api/courses/{_world.CourseId}/" + route
                .Replace("{group}", _world.GroupId.ToString())
                .Replace("{student}", _world.StudentA.ToString());
        using var request = Request(new HttpMethod(method), path);
        if (method == "POST")
            request.Content = route.EndsWith("members", StringComparison.Ordinal)
                ? JsonContent.Create(new { userId = _world.StudentA })
                : JsonContent.Create(new { name = "Unauthorized group" });

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        await using var db = new GroupsDbContext(_world.GroupOptions);
        Assert.That(await db.Groups.CountAsync(), Is.EqualTo(2));
        Assert.That(await db.GroupMembers.CountAsync(), Is.EqualTo(1));
    }

    [TestCase("synthetic-unknown-session")]
    [TestCase(SessionWorld.ExpiredToken)]
    [TestCase(SessionWorld.RevokedToken)]
    [TestCase(SessionWorld.MfaToken)]
    public async Task InvalidExpiredRevokedOrPendingSessionCannotUseTeacherHeader(string token)
    {
        using var request = Request(HttpMethod.Get, GroupsPath, token);
        request.Headers.Add("X-Test-User", _world.Teacher.ToString());

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [TestCase("X-Test-User")]
    public async Task IdentityHeaderWithoutCookieCannotAuthenticate(string header)
    {
        using var request = Request(HttpMethod.Get, GroupsPath);
        request.Headers.TryAddWithoutValidation(header, _world.Teacher.ToString());

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    [Test]
    public async Task ValidatedTeacherReachesRealServiceAndSuppliesCreatedBy()
    {
        using var request = Request(HttpMethod.Post, GroupsPath, SessionWorld.TeacherToken);
        request.Headers.Add("X-Test-User", _world.OtherTeacher.ToString());
        request.Headers.Add("X-Stub-User", _world.OtherTeacher.ToString());
        request.Content = JsonContent.Create(new { name = "Session-created group" });

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var created = await response.Content.ReadFromJsonAsync<GroupDto>();
        Assert.That(created, Is.Not.Null);
        await using var db = new GroupsDbContext(_world.GroupOptions);
        var saved = await db.Groups.SingleAsync(group => group.Id == created!.Id);
        Assert.That(saved.CreatedBy, Is.EqualTo(_world.Teacher));
        Assert.That(saved.CourseId, Is.EqualTo(_world.CourseId));
    }

    [TestCase(SessionWorld.TeacherToken)]
    [TestCase(SessionWorld.StudentAToken)]
    [TestCase(SessionWorld.AssistantToken)]
    public async Task CourseReadsAndListExposeOnlyAuthorizedCourses(string token)
    {
        await _world.SeedCoursesAsync();
        using var visibleRequest = Request(HttpMethod.Get, $"{CoursesPath}/{_world.CourseId}", token);
        using var deniedRequest = Request(HttpMethod.Get, $"{CoursesPath}/{_world.OtherCourseId}", token);
        using var missingRequest = Request(HttpMethod.Get, $"{CoursesPath}/{Guid.NewGuid()}", token);
        using var listRequest = Request(HttpMethod.Get, CoursesPath, token);

        using var visible = await _client.SendAsync(visibleRequest);
        using var denied = await _client.SendAsync(deniedRequest);
        using var missing = await _client.SendAsync(missingRequest);
        using var list = await _client.SendAsync(listRequest);

        Assert.Multiple(() =>
        {
            Assert.That(visible.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(missing.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(list.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });

        var course = await visible.Content.ReadFromJsonAsync<CourseDto>();
        var deniedProblem = await denied.Content.ReadFromJsonAsync<JsonObject>();
        var missingProblem = await missing.Content.ReadFromJsonAsync<JsonObject>();
        var courses = await list.Content.ReadFromJsonAsync<CourseDto[]>();
        Assert.That(deniedProblem, Is.Not.Null);
        Assert.That(missingProblem, Is.Not.Null);
        deniedProblem!.Remove("traceId");
        missingProblem!.Remove("traceId");
        Assert.Multiple(() =>
        {
            Assert.That(course?.Id, Is.EqualTo(_world.CourseId));
            Assert.That(JsonNode.DeepEquals(deniedProblem, missingProblem), Is.True);
            Assert.That(courses?.Select(item => item.Id), Is.EqualTo(new[] { _world.CourseId }));
        });
    }

    [Test]
    public async Task ArchiveWithAnotherSessionsCsrfPairDoesNotChangeCourse()
    {
        await _world.SeedCoursesAsync();
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false,
            BaseAddress = _client.BaseAddress!
        });
        var otherPair = await CsrfPair.FetchAsync(client, SessionWorld.OtherTeacherToken);
        var path = $"{CoursesPath}/{_world.CourseId}/archive";
        using var invalidRequest = Request(HttpMethod.Post, path);
        otherPair.ApplyTo(invalidRequest, SessionWorld.TeacherToken);

        using var denied = await client.SendAsync(invalidRequest);

        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        var problem = await denied.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.That(problem?.GetValueOrDefault("code"), Is.EqualTo(CsrfToken.InvalidCode));
        await using var db = new CoursesDbContext(_world.CourseOptions);
        var unchanged = await db.Courses.AsNoTracking().SingleAsync(course => course.Id == _world.CourseId);
        Assert.That(unchanged.Status, Is.EqualTo(CourseStatus.Active));
        Assert.That(unchanged.ArchivedAt, Is.Null);

        using var validRequest = Request(HttpMethod.Post, path, SessionWorld.TeacherToken);
        using var allowed = await _client.SendAsync(validRequest);
        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.NoContent));
    }

    [Test]
    public async Task CreateCourseUsesServerIdActorAndInitialState()
    {
        var suppliedId = Guid.NewGuid();
        using var request = Request(HttpMethod.Post, CoursesPath, SessionWorld.AdminToken);
        request.Content = JsonContent.Create(new
        {
            code = "SERVER-COURSE",
            name = "Server-controlled course",
            id = suppliedId,
            createdBy = _world.OtherTeacher,
            status = "Archived"
        });

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Created));
        var course = await response.Content.ReadFromJsonAsync<CourseDto>();
        Assert.That(course, Is.Not.Null);
        await using var db = new CoursesDbContext(_world.CourseOptions);
        var saved = await db.Courses.SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(saved.Id, Is.EqualTo(course!.Id).And.Not.EqualTo(suppliedId).And.Not.EqualTo(Guid.Empty));
            Assert.That(saved.CreatedBy, Is.EqualTo(_world.Admin));
            Assert.That(saved.Status, Is.EqualTo(CourseStatus.Active));
            Assert.That(course.Status, Is.EqualTo(nameof(CourseStatus.Active)));
        });

        using var read = Request(HttpMethod.Get, $"{CoursesPath}/{saved.Id}", SessionWorld.AdminToken);
        using var archive = Request(HttpMethod.Post, $"{CoursesPath}/{saved.Id}/archive", SessionWorld.AdminToken);
        using var list = Request(HttpMethod.Get, CoursesPath, SessionWorld.AdminToken);
        using var readResponse = await _client.SendAsync(read);
        using var archiveResponse = await _client.SendAsync(archive);
        using var listResponse = await _client.SendAsync(list);
        var listedCourses = await listResponse.Content.ReadFromJsonAsync<CourseDto[]>();
        Assert.Multiple(() =>
        {
            Assert.That(readResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(archiveResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(listResponse.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(listedCourses, Is.Empty);
        });
    }

    [TestCase(SessionWorld.TeacherToken)]
    [TestCase(SessionWorld.StudentAToken)]
    [TestCase(SessionWorld.AssistantToken)]
    public async Task ActiveCourseMembersWithoutAdministratorRoleCannotCreate(string token)
    {
        using var request = Request(HttpMethod.Post, CoursesPath, token);
        request.Content = JsonContent.Create(new { code = "DENIED", name = "Denied course" });

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await using var db = new CoursesDbContext(_world.CourseOptions);
        Assert.That(await db.Courses.AnyAsync(), Is.False);
    }

    [TestCase(SessionWorld.StudentAToken)]
    [TestCase(SessionWorld.AssistantToken)]
    [TestCase(SessionWorld.OtherTeacherToken)]
    public async Task ArchiveRequiresTeacherMembershipOnTheRequestedCourse(string token)
    {
        await _world.SeedCoursesAsync();
        using var request = Request(HttpMethod.Post, $"{CoursesPath}/{_world.CourseId}/archive", token);
        using var missing = Request(HttpMethod.Post, $"{CoursesPath}/{Guid.NewGuid()}/archive", token);

        using var response = await _client.SendAsync(request);
        using var missingResponse = await _client.SendAsync(missing);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(missingResponse.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        var deniedProblem = await response.Content.ReadFromJsonAsync<JsonObject>();
        var missingProblem = await missingResponse.Content.ReadFromJsonAsync<JsonObject>();
        Assert.That(deniedProblem, Is.Not.Null);
        Assert.That(missingProblem, Is.Not.Null);
        deniedProblem!.Remove("traceId");
        missingProblem!.Remove("traceId");
        Assert.That(JsonNode.DeepEquals(deniedProblem, missingProblem), Is.True);
        await using var db = new CoursesDbContext(_world.CourseOptions);
        Assert.That(await db.Courses.Where(course => course.Id == _world.CourseId)
            .Select(course => course.Status).SingleAsync(), Is.EqualTo(CourseStatus.Active));
    }

    [TestCase("account")]
    [TestCase("course")]
    [TestCase("status")]
    public async Task AuthorizationDeniesAnInexactOrInactiveMembership(string mismatch)
    {
        var membership = MembershipTestData.Enroll(
            mismatch == "course" ? _world.OtherCourseId : _world.CourseId,
            mismatch == "account" ? _world.OtherTeacher : _world.Teacher,
            MemberRole.Teacher, _world.Teacher, DateTimeOffset.UtcNow);
        if (mismatch == "status")
            Assert.That(membership.Leave(_world.Teacher, DateTimeOffset.UtcNow).IsSuccess, Is.True);
        _world.MembershipOverride = membership;

        using var scope = _factory.Services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ICourseAuthorization>();

        AssertDenied(await authorization.CanViewAsync(_world.Teacher, _world.CourseId));
        AssertDenied(await authorization.CanArchiveAsync(_world.Teacher, _world.CourseId));
    }

    [Test]
    public async Task AuthorizationReportsUnavailableWhenMembershipDatabaseIsUnavailable()
    {
        _world.MembershipFailure = new InvalidOperationException("Provider error.", new TimeoutException());
        using var scope = _factory.Services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ICourseAuthorization>();

        Assert.That((await authorization.CanViewAsync(_world.Teacher, _world.CourseId)).Error?.Type,
            Is.EqualTo(ErrorType.Unavailable));
        Assert.That((await authorization.CanArchiveAsync(_world.Teacher, _world.CourseId)).Error?.Type,
            Is.EqualTo(ErrorType.Unavailable));
    }

    [TestCase(ReadStatus.Unavailable, HttpStatusCode.ServiceUnavailable)]
    [TestCase(ReadStatus.Failed, HttpStatusCode.InternalServerError)]
    public async Task CourseReadPreservesExplicitMembershipFailure(ReadStatus status, HttpStatusCode expected)
    {
        await _world.SeedCoursesAsync();
        _world.MembershipReadFailure = status;
        using var request = Request(HttpMethod.Get, $"{CoursesPath}/{_world.CourseId}", SessionWorld.TeacherToken);
        using var response = await _client.SendAsync(request);
        Assert.That(response.StatusCode, Is.EqualTo(expected));
    }

    [Test]
    public async Task MembershipQueryDefectRemainsObservableThroughCourseService()
    {
        var defect = new PostgresException("Invalid column.", "ERROR", "ERROR", PostgresErrorCodes.UndefinedColumn);
        _world.MembershipFailure = defect;
        using var scope = _factory.Services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ICourseAuthorization>();

        Assert.That(Assert.ThrowsAsync<PostgresException>(() =>
            authorization.CanViewAsync(_world.Teacher, _world.CourseId)), Is.SameAs(defect));
        using var request = Request(HttpMethod.Get, $"{CoursesPath}/{_world.CourseId}", SessionWorld.TeacherToken);
        Assert.That(Assert.ThrowsAsync<PostgresException>(() => _client.SendAsync(request)), Is.SameAs(defect));
    }

    [Test]
    public async Task AuthorizationRejectsBlockedAdministratorAndPropagatesCancellation()
    {
        await using (var db = new PlatformIdentityDbContext(_world.IdentityOptions))
        {
            var admin = await db.Accounts.SingleAsync(account => account.Id == _world.Admin);
            admin.Status = Platform.Identity.Enums.AccountStatus.Blocked;
            await db.SaveChangesAsync();
        }

        using var scope = _factory.Services.CreateScope();
        var authorization = scope.ServiceProvider.GetRequiredService<ICourseAuthorization>();
        AssertDenied(await authorization.CanCreateAsync(_world.Admin));
        AssertDenied(await authorization.CanCreateAsync(Guid.NewGuid()));

        var ct = new CancellationToken(canceled: true);
        Assert.CatchAsync<OperationCanceledException>(() => authorization.CanCreateAsync(_world.Admin, ct));
        Assert.CatchAsync<OperationCanceledException>(() => authorization.CanViewAsync(_world.Teacher, _world.CourseId, ct));
        Assert.CatchAsync<OperationCanceledException>(() => authorization.CanArchiveAsync(_world.Teacher, _world.CourseId, ct));
    }

    private static void AssertDenied(Result<bool> result)
    {
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.False);
    }

    [TestCase(SessionWorld.StudentAToken)]
    public async Task ValidSessionDoesNotOverrideCourseRoleAuthorization(string token)
    {
        using var request = Request(HttpMethod.Get, GroupsPath, token);
        request.Headers.Add("X-Test-User", _world.Teacher.ToString());
        request.Headers.Add("X-Stub-User", _world.Teacher.ToString());
        request.Headers.Add("X-User-Id", _world.Teacher.ToString());

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        Assert.That(await response.Content.ReadAsStringAsync(), Does.Not.Contain("Private group"));
    }

    [Test]
    public async Task ValidTeacherCannotReadGroupFromAnotherCourseThroughSwappedId()
    {
        using var request = Request(HttpMethod.Get, GroupsPath + _world.OtherGroupId, SessionWorld.TeacherToken);

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task MaterialVisibilityUsesSessionUserDespiteSpoofedGroupMemberHeader()
    {
        var path = $"/api/materials/assignment/{_world.MaterialId}";
        using var allowedRequest = Request(HttpMethod.Get, path, SessionWorld.StudentAToken);
        using var allowed = await _client.SendAsync(allowedRequest);
        Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));

        using var deniedRequest = Request(HttpMethod.Get, path, SessionWorld.StudentBToken);
        deniedRequest.Headers.Add("X-Test-User", _world.StudentA.ToString());
        using var denied = await _client.SendAsync(deniedRequest);
        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task IdentityDoesNotLeakBetweenRequestsOnSameClient()
    {
        foreach (var (token, expected) in new (string?, HttpStatusCode)[]
        {
            (SessionWorld.TeacherToken, HttpStatusCode.OK),
            (SessionWorld.OtherTeacherToken, HttpStatusCode.NotFound),
            (null, HttpStatusCode.Unauthorized),
            (SessionWorld.TeacherToken, HttpStatusCode.OK)
        })
        {
            using var request = Request(HttpMethod.Get, GroupsPath, token);
            using var response = await _client.SendAsync(request);
            Assert.That(response.StatusCode, Is.EqualTo(expected));
        }
    }

    [TestCase(AccountStatus.Blocked, "groups")]
    [TestCase(AccountStatus.Inactive, "material")]
    public async Task AccountStatus_ChangesAreEnforcedOnNextRequestDespiteValidSession(
        AccountStatus deniedStatus, string resource)
    {
        var isMaterial = resource is "materials" or "material";
        var userId = isMaterial ? _world.StudentA : _world.Teacher;
        var token = isMaterial ? SessionWorld.StudentAToken : SessionWorld.TeacherToken;
        var path = resource switch
        {
            "groups" => GroupsPath,
            "group" => GroupsPath + _world.GroupId,
            "members" => GroupsPath + $"{_world.GroupId}/members",
            "materials" => $"/api/courses/{_world.CourseId}/materials",
            "material" => $"/api/materials/assignment/{_world.MaterialId}",
            _ => null
        };
        if (path is null)
        {
            Assert.Fail($"Unknown test resource '{resource}'.");
            return;
        }

        var protectedValue = resource switch
        {
            "members" => _world.StudentA.ToString(),
            "materials" or "material" => _world.MaterialId.ToString(),
            _ => "Private group"
        };

        using var activeRequest = Request(HttpMethod.Get, path, token);
        using var active = await _client.SendAsync(activeRequest);
        Assert.That(active.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await active.Content.ReadAsStringAsync(), Does.Contain(protectedValue));

        // Only the test reader changes. The IDN account, session and membership stay unchanged.
        _world.SetAccountStatus(userId, deniedStatus);
        await AssertSessionIsStillActive(token, userId);
        using var deniedRequest = Request(HttpMethod.Get, path, token);
        using var denied = await _client.SendAsync(deniedRequest);

        Assert.That(denied.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await AssertNoProtectedResourceData(denied);

        _world.SetAccountStatus(userId, AccountStatus.Active);
        using var restoredRequest = Request(HttpMethod.Get, path, token);
        using var restored = await _client.SendAsync(restoredRequest);
        Assert.That(restored.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(await restored.Content.ReadAsStringAsync(), Does.Contain(protectedValue));
    }

    [TestCase(AccountStatus.Blocked)]
    public async Task AccountStatus_NonActiveTeacherCannotCreateGroup(AccountStatus status)
    {
        _world.SetAccountStatus(_world.Teacher, status);
        await AssertSessionIsStillActive(SessionWorld.TeacherToken, _world.Teacher);
        using var request = Request(HttpMethod.Post, GroupsPath, SessionWorld.TeacherToken);
        request.Content = JsonContent.Create(new { name = "Status-denied group" });

        using var response = await _client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        await AssertNoProtectedResourceData(response);
        await using var db = new GroupsDbContext(_world.GroupOptions);
        Assert.That(await db.Groups.CountAsync(), Is.EqualTo(2));
        Assert.That(await db.Groups.AnyAsync(group => group.Name == "Status-denied group"), Is.False);
    }

    private async Task AssertSessionIsStillActive(string token, Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<ISessionManager>().ValidateAsync(token);
        Assert.That(session, Is.Not.Null);
        Assert.That(session!.UserId, Is.EqualTo(userId));
        Assert.That(session.Level, Is.EqualTo(AuthLevel.Active));
    }

    private async Task AssertNoProtectedResourceData(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        foreach (var value in new[]
        {
            "Private group", "Other group", _world.CourseId.ToString(), _world.OtherCourseId.ToString(),
            _world.GroupId.ToString(), _world.OtherGroupId.ToString(), _world.MaterialId.ToString(),
            _world.StudentA.ToString(), _world.Teacher.ToString()
        })
            Assert.That(body, Does.Not.Contain(value));
    }

    [TestCase("/api/courses/{course}/groups/")]
    [TestCase("/api/materials/assignment/{material}")]
    public async Task DevelopmentTeam21RoutesRejectMissingSessionBeforeEndpointExecution(string route)
    {
        // Exercise the Development session gate in isolation from host migrations and seeders.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Development",
            Args = []
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<IIdentityContext, SessionIdentityContext>();
        builder.Services.AddScoped<ICurrentActor, SessionCurrentActor>();
        builder.Services.AddScoped(_ => new PlatformIdentityDbContext(_world.IdentityOptions));
        builder.Services.AddSingleton<IMfaPolicy, NeverRequireMfa>();
        builder.Services.AddSingleton<ITrustedAuditWriter, NoOpTrustedAuditWriter>();
        builder.Services.AddSingleton<ITransactionalAuditWriter, NoOpTransactionalAuditWriter>();
        builder.Services.AddSingleton<AuditCorrelationContext, NoCorrelationContext>();
        builder.Services.AddScoped<IdentityAuditProducer>();
        builder.Services.AddScoped<ISessionManager>(provider => new SessionManager(
            provider.GetRequiredService<PlatformIdentityDbContext>(),
            Options.Create(new IdentitySessionOptions()),
            provider.GetRequiredService<IMfaPolicy>(),
            provider.GetRequiredService<IdentityAuditProducer>(),
            provider.GetRequiredService<AuditCorrelationContext>(),
            TimeProvider.System));
        await using var app = builder.Build();
        app.UseRouting();
        (bool IsAuthenticated, Guid? UserId)? observedActor = null;
        app.Use(async (context, next) =>
        {
            await next(context);
            var actor = context.RequestServices.GetRequiredService<ICurrentActor>();
            observedActor = (actor.IsAuthenticated, actor.UserId);
        });
        app.UseMiddleware<SessionCheckMiddleware>();
        var endpointExecuted = false;
        app.MapGet(route, () =>
        {
            endpointExecuted = true;
            return Results.NoContent();
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        var path = route.Replace("{course}", _world.CourseId.ToString())
            .Replace("{material}", _world.MaterialId.ToString());
        using var request = Request(HttpMethod.Get, path);
        request.Headers.Add("X-Test-User", _world.OtherTeacher.ToString());

        using var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.That(body?.GetValueOrDefault("code"), Is.EqualTo(SessionCheckMiddleware.InvalidSessionCode));
        Assert.That(endpointExecuted, Is.False);
        Assert.That(observedActor, Is.EqualTo((false, (Guid?)null)));

        await using var db = new GroupsDbContext(_world.GroupOptions);
        Assert.That(await db.Groups.CountAsync(), Is.EqualTo(2));
        Assert.That(await db.GroupMembers.CountAsync(), Is.EqualTo(1));
        Assert.That(await db.GroupMembers.AnyAsync(member =>
            member.GroupId == _world.GroupId && member.UserId == _world.StudentA && !member.IsDeleted), Is.True);
        Assert.That(await db.MaterialAudiences.CountAsync(), Is.EqualTo(1));
        Assert.That(await db.GroupMaterialAccesses.CountAsync(), Is.EqualTo(1));
    }

    private string GroupsPath => $"/api/courses/{_world.CourseId}/groups/";

    private static HttpRequestMessage Request(HttpMethod method, string path, string? token = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
            request.Headers.Add("Cookie", $"{SessionCookie.Name}={token}");
        return request;
    }

    private sealed class NeverRequireMfa : IMfaPolicy
    {
        public bool IsRequiredFor(AccountRole role) => false;
    }

    private sealed class NoCorrelationContext : AuditCorrelationContext
    {
        public string? CorrelationId => null;
    }

    private sealed class NoOpTrustedAuditWriter : ITrustedAuditWriter
    {
        public ValueTask<AuditWriteResult> WriteAsync(
            AuditEventDraft draft,
            AuditContext context,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuditWriteResult.Recorded(draft.EventId ?? Guid.NewGuid()));
    }

    private sealed class NoOpTransactionalAuditWriter : ITransactionalAuditWriter
    {
        public ValueTask<AuditWriteResult> WriteAsync(
            AuditEventDraft draft,
            AuditContext context,
            DbTransaction transaction,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AuditWriteResult.Recorded(draft.EventId ?? Guid.NewGuid()));
    }

    private sealed class SessionHostFactory(SessionWorld world) : WebApplicationFactory<Program>
    {
        public ServiceDescriptor[] ActorRegistrations { get; private set; } = [];
        public ServiceDescriptor[] IdentityRegistrations { get; private set; } = [];

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // The real host runs outside Development, so startup cannot apply migrations.
            builder.UseEnvironment("Testing");
            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureTestServices(services =>
            {
                ActorRegistrations = services.Where(service => service.ServiceType == typeof(ICurrentActor)).ToArray();
                IdentityRegistrations = services.Where(service => service.ServiceType == typeof(IIdentityContext)).ToArray();
                // Keep real SessionManager, middleware, identity adapter and Team 21 services.
                // Replace only stores and external account/course reader inputs.
                services.Replace(ServiceDescriptor.Scoped<PlatformIdentityDbContext>(
                    _ => new PlatformIdentityDbContext(world.IdentityOptions)));
                services.Replace(ServiceDescriptor.Scoped<IGroupsDbContext>(
                    _ => new GroupsDbContext(world.GroupOptions)));
                services.Replace(ServiceDescriptor.Scoped<ICoursesDbContext>(
                    _ => new CoursesDbContext(world.CourseOptions)));
                services.Replace(ServiceDescriptor.Scoped<ICourseAudit>(
                    provider => new TestCourseAudit(provider.GetRequiredService<IAuditTrail>())));
                services.Replace(ServiceDescriptor.Singleton<IGroupMutationAudit>(world.GroupAudit));
                services.Replace(ServiceDescriptor.Singleton<IMembershipStore>(world));
                services.Replace(ServiceDescriptor.Singleton<IAccountStatusReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseMembershipReader>(world));
                services.Replace(ServiceDescriptor.Singleton<ICourseStateReader>(world));
            });
        }
    }

    private sealed class SessionWorld : IAccountStatusReader, ICourseMembershipReader, ICourseStateReader, IMembershipStore,
        IDisposable
    {
        // Controlled Team 21 status input only; this is not an authoritative IDN repository.
        private readonly Dictionary<Guid, AccountStatus> _accountStatuses = new();
        private readonly SqliteConnection _coursesConnection = new("Data Source=:memory:");
        private readonly SqliteGroupsDatabase _groups = new();

        public const string TeacherToken = "synthetic-teacher-session";
        public const string OtherTeacherToken = "synthetic-other-teacher-session";
        public const string StudentAToken = "synthetic-student-a-session";
        public const string StudentBToken = "synthetic-student-b-session";
        public const string AssistantToken = "synthetic-assistant-session";
        public const string AdminToken = "synthetic-admin-session";
        public const string ExpiredToken = "synthetic-expired-session";
        public const string RevokedToken = "synthetic-revoked-session";
        public const string MfaToken = "synthetic-mfa-session";

        public Guid Teacher { get; } = Guid.NewGuid();
        public Guid OtherTeacher { get; } = Guid.NewGuid();
        public Guid StudentA { get; } = Guid.NewGuid();
        public Guid StudentB { get; } = Guid.NewGuid();
        public Guid Assistant { get; } = Guid.NewGuid();
        public Guid Admin { get; } = Guid.NewGuid();
        public CourseMember? MembershipOverride { get; set; }
        public Exception? MembershipFailure { get; set; }
        public ReadStatus? MembershipReadFailure { get; set; }
        public Guid CourseId { get; } = Guid.NewGuid();
        public Guid OtherCourseId { get; } = Guid.NewGuid();
        public Guid GroupId { get; } = Guid.NewGuid();
        public Guid OtherGroupId { get; } = Guid.NewGuid();
        public Guid MaterialId { get; } = Guid.NewGuid();
        public DbContextOptions<PlatformIdentityDbContext> IdentityOptions { get; } =
            new DbContextOptionsBuilder<PlatformIdentityDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        public DbContextOptions<GroupsDbContext> GroupOptions => _groups.Options;
        public RecordingGroupMutationAudit GroupAudit { get; } = new();
        public DbContextOptions<CoursesDbContext> CourseOptions { get; }

        public SessionWorld() =>
            CourseOptions = new DbContextOptionsBuilder<CoursesDbContext>().UseSqlite(_coursesConnection).Options;

        public void Dispose()
        {
            _groups.Dispose();
            _coursesConnection.Dispose();
        }

        public async Task SeedCoursesAsync()
        {
            await using var db = new CoursesDbContext(CourseOptions);
            db.Courses.AddRange(
                CourseFixture.Create("VISIBLE-COURSE", "Visible course", null, Teacher, id: CourseId),
                CourseFixture.Create("HIDDEN-COURSE", "Hidden course", null, OtherTeacher, id: OtherCourseId));
            await db.SaveChangesAsync();
        }

        public async Task SeedAsync()
        {
            await _coursesConnection.OpenAsync();
            await using (var courses = new CoursesDbContext(CourseOptions))
                await courses.Database.EnsureCreatedAsync();

            var now = DateTimeOffset.UtcNow;
            await using (var db = new PlatformIdentityDbContext(IdentityOptions))
            {
                foreach (var user in new[] { Teacher, OtherTeacher, StudentA, StudentB, Assistant, Admin })
                {
                    var role = user == Admin ? AccountRole.Administrator : AccountRole.Student;
                    db.Accounts.Add(new UserAccount(user, $"{user:N}@example.invalid", role: role));
                    _accountStatuses[user] = AccountStatus.Active;
                }
                foreach (var (token, user) in new[]
                {
                    (TeacherToken, Teacher), (OtherTeacherToken, OtherTeacher),
                    (StudentAToken, StudentA), (StudentBToken, StudentB),
                    (AssistantToken, Assistant), (AdminToken, Admin),
                    (ExpiredToken, Teacher), (RevokedToken, Teacher), (MfaToken, Teacher)
                })
                {
                    var session = new Session(Guid.NewGuid(), user,
                        SHA256.HashData(Encoding.UTF8.GetBytes(token)), Guid.NewGuid(),
                        token == MfaToken ? AuthLevel.MfaPending : AuthLevel.Active,
                        // Main's US-14 inactivity timeout refuses idle sessions, so live sessions start a minute ago.
                        token == ExpiredToken ? now.AddHours(-2) : now.AddMinutes(-1),
                        token == ExpiredToken ? now.AddHours(-1) : now.AddHours(1));
                    if (token == RevokedToken)
                        session.Revoke(now.AddMinutes(-1));
                    db.Sessions.Add(session);
                }
                await db.SaveChangesAsync();
            }

            await using var groups = new GroupsDbContext(GroupOptions);
            groups.Groups.AddRange(
                new Group { Id = GroupId, CourseId = CourseId, Name = "Private group", CreatedBy = Teacher },
                new Group { Id = OtherGroupId, CourseId = OtherCourseId, Name = "Other group", CreatedBy = OtherTeacher });
            groups.GroupMembers.Add(new GroupMember { GroupId = GroupId, UserId = StudentA, CreatedBy = Teacher });
            var audience = new MaterialAudience
            {
                CourseId = CourseId, MaterialId = MaterialId, MaterialType = MaterialType.Assignment,
                Visibility = MaterialVisibility.RestrictedToGroups, CreatedBy = Teacher
            };
            groups.MaterialAudiences.Add(audience);
            groups.GroupMaterialAccesses.Add(new GroupMaterialAccess
            {
                GroupId = GroupId, MaterialAudienceId = audience.Id, CreatedBy = Teacher
            });
            await groups.SaveChangesAsync();
        }

        public void SetAccountStatus(Guid accountId, AccountStatus status) => _accountStatuses[accountId] = status;

        public Task<AccountStatus> GetStatusAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(_accountStatuses.GetValueOrDefault(accountId, AccountStatus.Inactive));

        public Task<CourseMembership?> FindAsync(Guid accountId, Guid courseId, CancellationToken ct = default)
        {
            CourseRole? role = (accountId == Teacher && courseId == CourseId)
                || (accountId == OtherTeacher && courseId == OtherCourseId) ? CourseRole.Teacher
                : (accountId == StudentA || accountId == StudentB) && courseId == CourseId ? CourseRole.Student : null;
            return Task.FromResult(role is { } found
                ? new CourseMembership(courseId, found, Active: true, CanReview: false) : null);
        }

        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            Task.FromResult<CourseState?>(courseId == CourseId || courseId == OtherCourseId ? CourseState.Active : null);

        public async ValueTask<ReadResult<CourseMember>> FindActiveAsync(Guid courseId, Guid accountId, CancellationToken ct)
        {
            if (MembershipFailure is { } failure)
                return await ValueTask.FromException<ReadResult<CourseMember>>(failure);

            if (MembershipReadFailure == ReadStatus.Unavailable)
                return ReadResult<CourseMember>.Unavailable;
            if (MembershipReadFailure == ReadStatus.Failed)
                return ReadResult<CourseMember>.Failed;

            if (MembershipOverride is { } membership)
                return ReadResult<CourseMember>.Found(membership);

            var role = accountId == Assistant && courseId == CourseId
                ? MemberRole.Assistant
                : (await FindAsync(accountId, courseId, ct))?.Role switch
                {
                    CourseRole.Teacher => MemberRole.Teacher,
                    CourseRole.Student => MemberRole.Student,
                    _ => (MemberRole?)null
                };
            return role is { } memberRole
                ? ReadResult<CourseMember>.Found(MembershipTestData.Enroll(courseId, accountId, memberRole, Teacher,
                    DateTimeOffset.UtcNow))
                : ReadResult<CourseMember>.NotFound;
        }

        public ValueTask<AddMemberResult> AddAsync(
            CourseMember? member, Platform.Audit.Contracts.AuditContext? auditContext, CancellationToken ct) =>
            ValueTask.FromResult(AddMemberResult.AuditUnavailable);
    }
}
