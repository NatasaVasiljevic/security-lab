using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Api.Modules.MyAssignments;
using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Infrastructure;
using Platform.Identity.Enums;
using Platform.Identity.Interfaces.Sessions;
using Platform.Identity.Models.Sessions;
using Platform.Identity.Services.Sessions;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Platform.MyAssignments.Tests;

// ASN-02: uz MyAssignments:UseCourseMembership=true lista čita kurseve iz modula kurseva (ACC-01), a upis
// iz centralnih članstava (ACC-02), umesto iz razvojnih podataka. Zamenjeni su samo sesija i modul kurseva
// (on traži PostgreSQL); članstva su razvojna, ista kao za proveru upisa pri startu.
[TestFixture]
public sealed class MyAssignmentsCourseMembershipHttpTests
{
    private const string Route = "/api/me/assignments";
    private const string Token = "test-token";

    private static readonly Guid CourseOib = Guid.Parse(DevelopmentAssignmentData.CourseOib);
    private static readonly Guid CourseSecurity = Guid.Parse(DevelopmentAssignmentData.CourseSecurity);
    private static readonly Guid CourseOther = Guid.Parse(DevelopmentAssignmentData.CourseOther);

    [Test]
    public void Setting_RegistersMembershipReader_InsteadOfDevelopmentData()
    {
        using var factory = CreateFactory(FakeCourses.With(CourseOib));
        using var scope = factory.Services.CreateScope();

        Assert.That(
            scope.ServiceProvider.GetRequiredService<IStudentCourseReader>(),
            Is.InstanceOf<MembershipStudentCourseReader>());
    }

    // Kurs na kom student nije član se ne računa, iako ga modul kurseva vrati.
    [Test]
    public async Task Student_SeesAssignmentsOnlyOfCoursesWhereHeIsActiveStudent()
    {
        using var factory = CreateFactory(FakeCourses.With(CourseOib, CourseSecurity, CourseOther));

        var ids = await AssignmentIdsAsync(factory);

        Assert.That(ids, Does.Contain(DevelopmentAssignmentData.OibAssignmentId));
        Assert.That(ids, Does.Contain(DevelopmentAssignmentData.SecurityAssignmentId));
        Assert.That(ids, Does.Not.Contain(DevelopmentAssignmentData.OtherCourseAssignmentId));
    }

    // Arhiviran kurs nije aktivan: njegove dodele nestaju iz liste.
    [Test]
    public async Task ArchivedCourse_IsNotListed()
    {
        using var factory = CreateFactory(FakeCourses.With(CourseOib, CourseSecurity).Archive(CourseSecurity));

        var ids = await AssignmentIdsAsync(factory);

        Assert.That(ids, Does.Contain(DevelopmentAssignmentData.OibAssignmentId));
        Assert.That(ids, Does.Not.Contain(DevelopmentAssignmentData.SecurityAssignmentId));
    }

    // Modul kurseva ne odgovori: student ne vidi ništa (fail-closed), bez izmišljenih podataka.
    [Test]
    public async Task CourseModuleFailure_GivesEmptyList()
    {
        using var factory = CreateFactory(FakeCourses.Failing());

        var ids = await AssignmentIdsAsync(factory);

        Assert.That(ids, Is.Empty);
    }

    private static WebApplicationFactory<Program> CreateFactory(FakeCourses courses) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting(MyAssignmentsModule.UseCourseMembershipKey, "true");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISessionManager>();
                services.AddSingleton<ISessionManager>(new FixedSession(Guid.Parse(DevelopmentAssignmentData.StudentId)));
                services.RemoveAll<ICourseService>();
                services.AddSingleton<ICourseService>(courses);
            });
        });

    private static async Task<Guid[]> AssignmentIdsAsync(WebApplicationFactory<Program> factory)
    {
        using var client = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, Route);
        request.Headers.Add("Cookie", $"{SessionCookie.Name}={Token}");

        var response = await client.SendAsync(request);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("assignments").EnumerateArray()
            .Select(a => a.GetProperty("assignmentId").GetGuid())
            .ToArray();
    }

    // Glumi modul kurseva: vraća zadate kurseve ili grešku.
    private sealed class FakeCourses : ICourseService
    {
        private readonly List<CourseDto> _courses;
        private readonly bool _failing;

        private FakeCourses(List<CourseDto> courses, bool failing)
        {
            _courses = courses;
            _failing = failing;
        }

        public static FakeCourses With(params Guid[] ids) =>
            new(ids.Select(id => Course(id, archived: false)).ToList(), failing: false);

        public static FakeCourses Failing() => new([], failing: true);

        public FakeCourses Archive(Guid id)
        {
            var index = _courses.FindIndex(c => c.Id == id);
            _courses[index] = Course(id, archived: true);
            return this;
        }

        public Task<Result<IReadOnlyList<CourseDto>>> GetCoursesAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_failing
                ? Result<IReadOnlyList<CourseDto>>.Failure(Error.Unavailable("Courses unavailable."))
                : Result<IReadOnlyList<CourseDto>>.Success(_courses.ToList()));

        public Task<Result<CourseDto>> GetCourseAsync(Guid courseId, CancellationToken cancellationToken = default)
        {
            var course = _courses.FirstOrDefault(c => c.Id == courseId);
            return Task.FromResult(course is null || _failing
                ? Result<CourseDto>.Failure(Error.NotFound("Not found."))
                : Result<CourseDto>.Success(course));
        }

        public Task<Result<CourseDto>> CreateAsync(CreateCourseRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result<CourseDto>.Failure(Error.NotFound("Not used.")));

        public Task<Result> ArchiveAsync(Guid courseId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Result.Failure(Error.NotFound("Not used.")));

        private static CourseDto Course(Guid id, bool archived) =>
            new(id, "C", "Kurs", "", archived ? "Archived" : "Active", DateTime.UtcNow, archived ? DateTime.UtcNow : null);
    }

    private sealed class FixedSession(Guid userId) : ISessionManager
    {
        public Task<ValidateSession?> ValidateAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<ValidateSession?>(
                token == Token ? new ValidateSession(Guid.NewGuid(), userId, AuthLevel.Active) : null);

        public Task<int> RevokeAllForUser(Guid userId, string reason, CancellationToken ct = default) =>
            Task.FromResult(0);

        public Task<bool> RevokeSession(Guid ownerUserId, Guid sessionHandle, CancellationToken ct = default) =>
            Task.FromResult(false);

        public Task<IReadOnlyList<SessionInfo>> ListForUser(Guid userId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SessionInfo>>(Array.Empty<SessionInfo>());
    }
}
