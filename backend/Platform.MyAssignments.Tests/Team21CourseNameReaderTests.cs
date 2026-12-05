using Platform.Api.Modules.MyAssignments;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Platform.MyAssignments.Tests;

// ASN-02: adapter nad modulom kurseva Tima 21. Naziv dobija samo kurs koji Tim 21 vrati pozivaocu.
[TestFixture]
public class Team21CourseNameReaderTests
{
    private static readonly Guid Visible = Guid.Parse("21000000-0000-0000-0000-000000000001");
    private static readonly Guid Foreign = Guid.Parse("21000000-0000-0000-0000-000000000002");

    [Test]
    public async Task VisibleCourse_GetsName_ForeignCourseIsOmitted()
    {
        var courses = new FakeCourses(Visible);
        var reader = new Team21CourseNameReader(courses);

        var names = await reader.GetNamesAsync([Visible.ToString(), Foreign.ToString()]);

        Assert.That(names[Visible.ToString()], Is.EqualTo("Kurs " + Visible));
        Assert.That(names.ContainsKey(Foreign.ToString()), Is.False);
    }

    [Test]
    public async Task InvalidOrEmptyId_IsSkipped_WithoutCallingTeam21()
    {
        var courses = new FakeCourses(Visible);
        var reader = new Team21CourseNameReader(courses);

        var names = await reader.GetNamesAsync(["course-oib", Guid.Empty.ToString()]);

        Assert.That(names, Is.Empty);
        Assert.That(courses.Requested, Is.Empty);
    }

    [Test]
    public async Task SameCourseTwice_IsRequestedOnce()
    {
        var courses = new FakeCourses(Visible);
        var reader = new Team21CourseNameReader(courses);

        await reader.GetNamesAsync([Visible.ToString(), Visible.ToString()]);

        Assert.That(courses.Requested, Is.EqualTo(new[] { Visible }));
    }

    private sealed class FakeCourses(params Guid[] visible) : ICourseService
    {
        public List<Guid> Requested { get; } = new();

        public Task<Result<CourseDto>> GetCourseAsync(Guid courseId, CancellationToken cancellationToken = default)
        {
            Requested.Add(courseId);
            return Task.FromResult(visible.Contains(courseId)
                ? Result<CourseDto>.Success(new CourseDto(courseId, "C", "Kurs " + courseId, "", "Active", DateTime.UtcNow, null))
                : Result<CourseDto>.Failure(Error.NotFound("Course not found.")));
        }

        // Adapter ove metode ne koristi.
        public Task<Result<CourseDto>> CreateAsync(CreateCourseRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(Result<CourseDto>.Failure(Error.NotFound("Not used.")));

        public Task<Result> ArchiveAsync(Guid courseId, CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Failure(Error.NotFound("Not used.")));

        public Task<Result<IReadOnlyList<CourseDto>>> GetCoursesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(Result<IReadOnlyList<CourseDto>>.Failure(Error.NotFound("Not used.")));
    }
}
