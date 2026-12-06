using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Infrastructure;

namespace Platform.MyAssignments.Tests;

// ASN-02: pravi servis i pravi (privremeni) podaci; zamenjena je samo sesija.
[TestFixture]
public class MyAssignmentsWithDataTests
{
    private const string Route = "/api/me/assignments";
    private const string Token = "test-token";

    private static WebApplicationFactory<Program> CreateFactory(
        string environment,
        Guid studentId,
        Action<IServiceCollection>? configure = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(new FixedSession(studentId));
                configure?.Invoke(services);
            });
        });

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={Token}");
        return await client.SendAsync(request);
    }

    [Test]
    public async Task EnrolledStudent_SeesCourseNames()
    {
        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var names = json.RootElement.GetProperty("assignments").EnumerateArray()
            .ToDictionary(a => a.GetProperty("assignmentId").GetGuid(), a => a.GetProperty("courseName").GetString());

        Assert.That(names[DevelopmentAssignmentData.OibAssignmentId], Is.EqualTo("Osnove informacione bezbednosti"));
        Assert.That(names[DevelopmentAssignmentData.SecurityAssignmentId], Is.EqualTo("Bezbednost veb aplikacija"));
    }

    // ASN-07: zaključana dodela navodi ID dodele koju treba prvo uraditi, a ta dodela u istoj listi ima naziv.
    [Test]
    public async Task LockedAssignment_RequiredAssignmentHasLabTitle()
    {
        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("assignments").EnumerateArray()
            .ToDictionary(a => a.GetProperty("assignmentId").GetGuid());

        var required = items[DevelopmentLockData.LockedAssignmentId]
            .GetProperty("missingAssignmentIds").EnumerateArray().Single().GetGuid();
        Assert.That(items[required].GetProperty("labTitle").GetString(), Is.EqualTo("SQL injection: osnove"));
        Assert.That(items[DevelopmentLockData.LockedAssignmentId].GetProperty("labTitle").GetString(),
            Is.EqualTo("SQL injection: napredno"));
    }

    // Dodela bez poznatog naziva laboratorije i dalje je u listi, sa labTitle = null.
    [Test]
    public async Task AssignmentWithoutKnownLabTitle_IsListedWithNullTitle()
    {
        var unknown = new Assignment(
            Guid.NewGuid(), DevelopmentAssignmentData.CourseOib, "rev-nepoznata", null,
            new DateTimeOffset(2030, 1, 31, 22, 59, 0, TimeSpan.Zero), 3, AssignmentScope.Course);

        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        await factory.Services.GetRequiredService<IAssignmentRepository>().AddAsync(unknown);
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("assignments").EnumerateArray()
            .Single(a => a.GetProperty("assignmentId").GetGuid() == unknown.Id);
        Assert.That(item.GetProperty("labTitle").ValueKind, Is.EqualTo(JsonValueKind.Null));
    }

    [Test]
    public async Task EnrolledStudent_GetsOnlyAssignmentsOfOwnCourses()
    {
        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var ids = json.RootElement.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("assignmentId").GetGuid())
            .ToArray();

        Assert.That(ids, Is.EquivalentTo(new[]
        {
            DevelopmentAssignmentData.OibAssignmentId,
            DevelopmentAssignmentData.SecurityAssignmentId,
            DevelopmentLockData.LockedAssignmentId,
            DevelopmentLockData.UnlockedAssignmentId
        }));
        Assert.That(ids, Does.Not.Contain(DevelopmentAssignmentData.OtherCourseAssignmentId));
    }

    // ASN-07: dodela sa nepoloženim preduslovom je u odgovoru označena kao zaključana.
    [Test]
    public async Task Response_MarksAssignmentWithUnfinishedPrerequisiteAsLocked()
    {
        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("assignments").EnumerateArray()
            .ToDictionary(a => a.GetProperty("assignmentId").GetGuid());

        var locked = items[DevelopmentLockData.LockedAssignmentId];
        Assert.That(locked.GetProperty("isLocked").GetBoolean(), Is.True);
        Assert.That(
            locked.GetProperty("missingAssignmentIds").EnumerateArray().Select(x => x.GetGuid()),
            Is.EquivalentTo(new[] { DevelopmentAssignmentData.OibAssignmentId }));

        var unlocked = items[DevelopmentLockData.UnlockedAssignmentId];
        Assert.That(unlocked.GetProperty("isLocked").GetBoolean(), Is.False);

        // ASN-10: isti ishod i kao osnovni razlog za studenta.
        Assert.That(locked.GetProperty("availability").GetString(), Is.EqualTo("locked"));
        Assert.That(unlocked.GetProperty("availability").GetString(), Is.EqualTo("available"));
    }

    // ASN-05 + ASN-02 (S3): na stvarnoj HTTP granici student vidi dodelu svoje grupe,
    // a dodela tuđe grupe se ne pojavljuje nigde u odgovoru (ni ID ni revizija).
    // Grupa se čita iz sačuvane dodele, nikad iz zahteva.
    [Test]
    public async Task GroupAssignment_OfOtherGroup_IsAbsentFromHttpResponse()
    {
        var due = new DateTimeOffset(2027, 1, 31, 22, 59, 0, TimeSpan.Zero);
        var ownGroup = new Assignment(
            Guid.NewGuid(), DevelopmentAssignmentData.CourseOib, "rev-grupa-a", null, due, 3,
            AssignmentScope.Group, groupId: "grupa-a");
        var otherGroup = new Assignment(
            Guid.NewGuid(), DevelopmentAssignmentData.CourseOib, "rev-grupa-b", null, due, 3,
            AssignmentScope.Group, groupId: "grupa-b");

        using var factory = CreateFactory("Development", Guid.Parse(DevelopmentAssignmentData.StudentId));
        var repository = factory.Services.GetRequiredService<IAssignmentRepository>();
        await repository.AddAsync(ownGroup);
        await repository.AddAsync(otherGroup);
        var groups = factory.Services.GetRequiredService<InMemoryGroupMembership>();
        groups.Add(DevelopmentAssignmentData.CourseOib, "grupa-a", DevelopmentAssignmentData.StudentId);
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        var ids = json.RootElement.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("assignmentId").GetGuid())
            .ToArray();

        Assert.That(ids, Does.Contain(ownGroup.Id));
        Assert.That(ids, Does.Not.Contain(otherGroup.Id));
        Assert.That(body, Does.Not.Contain(otherGroup.Id.ToString()));
        Assert.That(body, Does.Not.Contain("rev-grupa-b"));
    }

    [Test]
    public async Task StudentWithoutEnrollment_GetsEmptyList()
    {
        using var factory = CreateFactory("Development", Guid.NewGuid());
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.That(json.RootElement.GetProperty("assignments").GetArrayLength(), Is.EqualTo(0));
    }

    // Van Developmenta upisi i dodele nisu povezani: kontrolisan 503, bez izmišljenih podataka.
    [Test]
    public async Task OutsideDevelopment_FailsClosed_InsteadOfReturningInventedData()
    {
        using var factory = CreateFactory("Production", Guid.Parse(DevelopmentAssignmentData.StudentId));
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        await AssertServiceUnavailableAsync(response);
    }

    // ASN-07: lista radi, ali preduslovi i pokušaji nisu povezani van Developmenta.
    // Endpoint ne sme da vrati listu bez zaključavanja (sve „otključano“), nego kontrolisan 503.
    [Test]
    public async Task OutsideDevelopment_LockDependenciesUnavailable_Returns503WithoutData()
    {
        using var factory = CreateFactory(
            "Production",
            Guid.Parse(DevelopmentAssignmentData.StudentId),
            services =>
            {
                // Lista radi (pravi servis nad privremenim podacima), a zaključavanje ostaje nedostupno.
                services.RemoveAll<IStudentCourseReader>();
                services.AddSingleton<IStudentCourseReader, DevelopmentStudentCourseReader>();
                services.RemoveAll<IAssignmentRepository>();
                services.AddSingleton<IAssignmentRepository, DevelopmentAssignmentRepository>();
                services.RemoveAll<IMyAssignmentsService>();
                services.AddScoped<IMyAssignmentsService, MyAssignmentsService>();
            });
        using var client = factory.CreateClient();

        var response = await GetAsync(client);

        await AssertServiceUnavailableAsync(response);
    }

    private static async Task AssertServiceUnavailableAsync(HttpResponseMessage response)
    {
        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));

        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.That(json.RootElement.GetProperty("error").GetString(), Is.EqualTo("service_unavailable"));
        Assert.That(json.RootElement.GetProperty("correlationId").GetString(), Is.Not.Empty);

        // Bez podataka i bez detalja greške (imena klasa, poruke izuzetka).
        Assert.That(json.RootElement.TryGetProperty("assignments", out _), Is.False);
        Assert.That(body, Does.Not.Contain("Unavailable"));
        Assert.That(body, Does.Not.Contain(DevelopmentAssignmentData.OibAssignmentId.ToString()));
    }

    private sealed class FixedSession(Guid userId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default)
            => Task.FromResult<ValidateSession?>(
                token == Token ? new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active) : null);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default)
            => Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }
}
