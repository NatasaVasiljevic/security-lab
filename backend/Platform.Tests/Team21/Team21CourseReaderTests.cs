using Microsoft.EntityFrameworkCore;
using Npgsql;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Team21.Integration;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Contracts;
using Platform.Membership.Domain;
using Team21.Acc.Core.Courses;
using Team21.Acc.Infrastructure.Courses.Data;
using Team21.Acc.Infrastructure.Courses.Services;

namespace Platform.Tests.Team21;

public class Team21CourseReaderTests
{
    [TestCase(CourseEnrollmentDecision.Open, false)]
    [TestCase(CourseEnrollmentDecision.Archived, true)]
    [TestCase(CourseEnrollmentDecision.NotFound, null)]
    public async Task FindAsync_MapsDecisionAndForwardsCourseIdAndToken(
        CourseEnrollmentDecision decision, bool? isArchived)
    {
        var courseId = Guid.NewGuid();
        using var cancellation = new CancellationTokenSource();
        var reader = new Team21CourseReader(new TestEnrollmentPolicy((id, token) =>
        {
            Assert.That(id, Is.EqualTo(courseId));
            Assert.That(token, Is.EqualTo(cancellation.Token));
            return Task.FromResult(decision);
        }));

        var actual = await reader.FindAsync(courseId, cancellation.Token);
        var expected = isArchived is bool archived ? new CourseInfo(courseId, archived) : null;

        Assert.That(actual.Status, Is.EqualTo(expected is null ? ReadStatus.NotFound : ReadStatus.Found));
        Assert.That(actual.Value, Is.EqualTo(expected));
    }

    [TestCase(PostgresErrorCodes.CannotConnectNow, ReadStatus.Unavailable)]
    [TestCase(PostgresErrorCodes.UndefinedColumn, ReadStatus.Failed)]
    public async Task FindAsync_ReportsDatabaseFailuresWithoutClaimingCourseAbsence(string sqlState, ReadStatus expected)
    {
        var failure = new PostgresException("Fixture database failure.", "ERROR", "ERROR", sqlState);
        var reader = new Team21CourseReader(new TestEnrollmentPolicy(
            (_, _) => Task.FromException<CourseEnrollmentDecision>(failure)));

        var result = await reader.FindAsync(Guid.NewGuid());

        Assert.That(result.Status, Is.EqualTo(expected));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public void FindAsync_WhenAlreadyCanceled_SkipsThePolicy()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var consulted = false;
        var reader = new Team21CourseReader(new TestEnrollmentPolicy((_, _) =>
        {
            consulted = true;
            return Task.FromResult(CourseEnrollmentDecision.Open);
        }));

        var lookup = reader.FindAsync(Guid.Empty, cancellation.Token);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lookup.IsCanceled, Is.True);
            Assert.That(consulted, Is.False);
        }
    }

    [Test]
    public async Task FindAsync_WhenPolicyCancels_PreservesCanceledOutcome()
    {
        using var cancellation = new CancellationTokenSource();
        var reader = new Team21CourseReader(new TestEnrollmentPolicy((_, token) =>
        {
            cancellation.Cancel();
            return Task.FromCanceled<CourseEnrollmentDecision>(token);
        }));

        var lookup = reader.FindAsync(Guid.NewGuid(), cancellation.Token).AsTask();
        await Task.WhenAny(lookup);

        Assert.That(lookup.IsCanceled, Is.True);
    }

    [Test]
    public async Task Enrollment_BeforeAndAfterArchiving_PreservesExistingMembership()
    {
        var options = new DbContextOptionsBuilder<CoursesDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        await using var courses = new CoursesDbContext(options);
        await using var enrollmentCourses = new CoursesDbContext(options);
        var actorId = Guid.NewGuid();
        var creation = Course.Create("OIB-TEST", "Enrollment test", null, actorId);
        Assert.That(creation.IsSuccess, Is.True, creation.Error?.Message);
        var course = creation.Value!;
        courses.Courses.Add(course);
        await courses.SaveChangesAsync();

        var members = new RecordingMembershipStore();
        var reader = new Team21CourseReader(new CourseEnrollmentPolicy(enrollmentCourses));
        var enrollment = new MembershipService(new AllowEnrollment(), reader, new ActiveAccount(), members,
            TimeProvider.System);
        var caller = new SubjectRef(actorId.ToString("D"), AccountState.Active);
        var studentId = Guid.NewGuid();

        var before = await enrollment.EnrollStudentAsync(caller, course.Id, studentId, "corr-test");
        Assert.That(before.Outcome, Is.EqualTo(EnrollmentOutcome.Enrolled));

        Assert.That(course.Archive(actorId).IsSuccess, Is.True);
        await courses.SaveChangesAsync();

        var archived = await enrollment.EnrollStudentAsync(caller, course.Id, Guid.NewGuid(), "corr-test");
        var missing = await enrollment.EnrollStudentAsync(caller, Guid.NewGuid(), Guid.NewGuid(), "corr-test");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(archived.Outcome, Is.EqualTo(EnrollmentOutcome.CourseArchived));
            Assert.That(missing.Outcome, Is.EqualTo(EnrollmentOutcome.CourseNotFound));
            Assert.That(members.Records, Is.EqualTo(new[] { before.Member }));
            Assert.That(before.Member?.AccountId, Is.EqualTo(studentId));
            Assert.That(before.Member?.Status, Is.EqualTo(MemberStatus.Active));
        }
    }

    private sealed class TestEnrollmentPolicy(Func<Guid, CancellationToken, Task<CourseEnrollmentDecision>> check)
        : ICourseEnrollmentPolicy
    {
        public Task<CourseEnrollmentDecision> CheckAsync(Guid courseId, CancellationToken cancellationToken = default) =>
            check(courseId, cancellationToken);
    }

    private sealed class AllowEnrollment : IAccessDecision
    {
        public ValueTask<AccessDecision> DecideAsync(AccessRequest request, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(AccessDecision.Allow("test.enroll", request.CorrelationId));
    }

    private sealed class ActiveAccount : IAccountStatusReader
    {
        public ValueTask<ReadResult<AccountState>> GetStatusAsync(Guid accountId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(ReadResult<AccountState>.Found(AccountState.Active));
    }

    private sealed class RecordingMembershipStore : IMembershipStore
    {
        private readonly List<CourseMember> _records = [];

        public IReadOnlyList<CourseMember> Records => _records;

        public ValueTask<ReadResult<CourseMember>> FindActiveAsync(
            Guid courseId, Guid accountId, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(_records.Find(member =>
                member.CourseId == courseId && member.AccountId == accountId && member.Status == MemberStatus.Active) is { } found
                ? ReadResult<CourseMember>.Found(found)
                : ReadResult<CourseMember>.NotFound);

        public ValueTask<AddMemberResult> AddAsync(
            CourseMember? member, AuditContext? auditContext, CancellationToken cancellationToken = default)
        {
            Assert.That(member, Is.Not.Null);
            Assert.That(auditContext, Is.Not.Null);
            _records.Add(member!);
            return ValueTask.FromResult(AddMemberResult.Added);
        }
    }
}
