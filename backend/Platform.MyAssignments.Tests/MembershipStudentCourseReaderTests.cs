using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.MyAssignments;
using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;

namespace Platform.MyAssignments.Tests;

// ASN-02 TIM 16 (Danica): adapter za IStudentCourseReader nad modulima tima 21 i clanstava.
// Student dobija samo nearhivirane kurseve na kojima je aktivan student.
[TestFixture]
public class MembershipStudentCourseReaderTests
{
    private static readonly Guid Student = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid CourseA = Guid.Parse("21000000-0000-0000-0000-000000000001");
    private static readonly Guid CourseB = Guid.Parse("21000000-0000-0000-0000-000000000002");

    // Pozitivan: aktivan student dobija kurs; kurs gde je nastavnik se ne racuna.
    [Test]
    public async Task ActiveStudent_GetsOnlyCoursesWhereHeIsStudent()
    {
        var courses = FakeCourses.With(Course(CourseA), Course(CourseB));
        var memberships = new FakeMemberships()
            .Add(CourseA, CourseRole.Student, MembershipStatus.Active)
            .Add(CourseB, CourseRole.Teacher, MembershipStatus.Active);
        var reader = new MembershipStudentCourseReader(courses, memberships);

        var result = await reader.GetActiveCourseIdsAsync(Student.ToString());

        Assert.That(result, Is.EqualTo(new[] { CourseA.ToString("D") }));
    }

    // Negativan (ACC-17): ispisan ili suspendovan student nema kurs.
    [TestCase(MembershipStatus.Left)]
    [TestCase(MembershipStatus.Suspended)]
    public async Task InactiveMembership_IsNotCounted(MembershipStatus status)
    {
        var courses = FakeCourses.With(Course(CourseA));
        var memberships = new FakeMemberships().Add(CourseA, CourseRole.Student, status);
        var reader = new MembershipStudentCourseReader(courses, memberships);

        var result = await reader.GetActiveCourseIdsAsync(Student.ToString());

        Assert.That(result, Is.Empty);
    }

    // Negativan: arhiviran kurs nije aktivan, ni kad je clanstvo aktivno.
    [Test]
    public async Task ArchivedCourse_IsNotCounted()
    {
        var courses = FakeCourses.With(Course(CourseA, archived: true));
        var memberships = new FakeMemberships().Add(CourseA, CourseRole.Student, MembershipStatus.Active);
        var reader = new MembershipStudentCourseReader(courses, memberships);

        var result = await reader.GetActiveCourseIdsAsync(Student.ToString());

        Assert.That(result, Is.Empty);
    }

    // Negativan (fail closed): kad tim 21 vrati gresku, student ne dobija nijedan kurs.
    [Test]
    public async Task Team21Failure_GivesEmptyList()
    {
        var reader = new MembershipStudentCourseReader(FakeCourses.Failing(), new FakeMemberships());

        var result = await reader.GetActiveCourseIdsAsync(Student.ToString());

        Assert.That(result, Is.Empty);
    }

    // Negativan: neispravan ID studenta daje praznu listu, bez poziva tima 21.
    [TestCase("ana")]
    [TestCase("00000000-0000-0000-0000-000000000000")]
    public async Task InvalidStudentId_GivesEmptyList_WithoutCallingTeam21(string studentId)
    {
        var courses = FakeCourses.With(Course(CourseA));
        var reader = new MembershipStudentCourseReader(courses, new FakeMemberships());

        var result = await reader.GetActiveCourseIdsAsync(studentId);

        Assert.That(result, Is.Empty);
        Assert.That(courses.Calls, Is.EqualTo(0));
    }

    private static CourseDto Course(Guid id, bool archived = false)
        => new(id, "C", "Kurs", "", archived ? "Archived" : "Active", DateTime.UtcNow, archived ? DateTime.UtcNow : null);

    // Glumi modul kurseva tima 21.
    private sealed class FakeCourses : ICourseService
    {
        private readonly Result<IReadOnlyList<CourseDto>> _result;

        private FakeCourses(Result<IReadOnlyList<CourseDto>> result) => _result = result;

        public int Calls { get; private set; }

        public static FakeCourses With(params CourseDto[] courses)
            => new(Result<IReadOnlyList<CourseDto>>.Success(courses));

        public static FakeCourses Failing()
            => new(Result<IReadOnlyList<CourseDto>>.Failure(Error.Unavailable("Courses unavailable.")));

        public Task<Result<IReadOnlyList<CourseDto>>> GetCoursesAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(_result);
        }

        // Adapter ove metode ne koristi.
        public Task<Result<CourseDto>> GetCourseAsync(Guid courseId, CancellationToken cancellationToken = default)
            => Task.FromResult(Result<CourseDto>.Failure(Error.NotFound("Not used.")));

        public Task<Result<CourseDto>> CreateAsync(CreateCourseRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(Result<CourseDto>.Failure(Error.NotFound("Not used.")));

        public Task<Result> ArchiveAsync(Guid courseId, CancellationToken cancellationToken = default)
            => Task.FromResult(Result.Failure(Error.NotFound("Not used.")));
    }

    // Glumi centralni modul clanstava: clanstva studenta Student koja mu zadamo.
    private sealed class FakeMemberships : IMembershipReader
    {
        private readonly Dictionary<Guid, CourseMembership> _items = new();

        public FakeMemberships Add(Guid courseId, CourseRole role, MembershipStatus status)
        {
            _items[courseId] = new CourseMembership(Student, courseId, role, status, new HashSet<string>());
            return this;
        }

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            CourseMembership? membership = accountId == Student && _items.TryGetValue(courseId, out var found)
                ? found
                : null;
            return ValueTask.FromResult(membership);
        }
    }
}