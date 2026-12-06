using Platform.AssignmentOverview.Domain;
using Platform.AssignmentOverview.Application;
using Platform.AssignmentOverview.Tests.Support;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Application;

namespace Platform.AssignmentOverview.Tests;

// ASN-02 TIM 16
// Kriterijum: "Student vidi samo aktivne dodele svojih kurseva."
[TestFixture]
public sealed class MyAssignmentsServiceTests
{
    private FakeStudentCourseReader _courses = null!;
    private FakeAssignmentRepository _assignments = null!;
    private MyAssignmentsService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _courses = new FakeStudentCourseReader();
        _assignments = new FakeAssignmentRepository();
        _service = new MyAssignmentsService(_courses, _assignments);
    }

    // Pozitivan: student vidi dodele sa svojih kurseva.
    [Test]
    public async Task Student_SeesAssignmentsFromOwnCourses()
    {
        var oib = NewAssignment("oib");
        var mreze = NewAssignment("mreze");
        _courses.Enroll("ana", "oib", "mreze");
        _assignments.Add(oib, mreze);

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(
            result.Select(v => v.AssignmentId),
            Is.EquivalentTo(new[] { oib.Id, mreze.Id }));
    }

    // Negativan: dodela sa kursa na koji student nije upisan se ne vidi.
    [Test]
    public async Task Student_DoesNotSeeAssignmentFromOtherCourse()
    {
        _courses.Enroll("ana", "oib");
        _assignments.Add(NewAssignment("baze"));

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(result, Is.Empty);
    }

    // Negativan: cak i ako tudji modul greskom vrati tudju dodelu, servis je izbacuje.
    [Test]
    public async Task ForeignAssignment_IsFilteredEvenIfRepositoryReturnsIt()
    {
        var own = NewAssignment("oib");
        _courses.Enroll("ana", "oib");
        _assignments.Add(own, NewAssignment("baze"));
        _assignments.ReturnAllCourses = true;

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(
            result.Select(v => v.AssignmentId),
            Is.EqualTo(new[] { own.Id }));
    }

    // Negativan: prazan ID studenta se odbija.
    [Test]
    public async Task EmptyStudentId_IsRejected()
    {
        var result = await _service.GetForStudentAsync("");

        Assert.That(result.Status, Is.EqualTo(OverviewStatus.InvalidStudent));
        Assert.That(result.Value, Is.Null);
    }
    
    
    // Negativan (sprint 2): arhivirana (i otkazana) dodela se ne vidi.
    [Test]
    public async Task ArchivedAssignment_IsNotShown()
    {
        var active = NewAssignment("oib");
        var archived = new Assignment(
            Guid.NewGuid(), "oib", "rev-1",
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(7), 3,
            AssignmentScope.Course,
            status: AssignmentStatus.Archived);
        _courses.Enroll("ana", "oib");
        _assignments.Add(active, archived);

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(
            result.Select(v => v.AssignmentId),
            Is.EqualTo(new[] { active.Id }));
    }

    // Negativan (sprint 2, ASN-20): ista dodela se prikazuje samo jednom.
    [Test]
    public async Task DuplicateAssignment_IsShownOnlyOnce()
    {
        var assignment = NewAssignment("oib");
        _courses.Enroll("ana", "oib");
        _assignments.Add(assignment, assignment);

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(result, Has.Count.EqualTo(1));
    }

    // ASN-10: dostupnost računa server po pravilu tima 15, u jednom serverskom trenutku.
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private async Task<AssignmentAvailability> AvailabilityAtNowAsync(Assignment assignment)
    {
        _courses.Enroll("ana", assignment.CourseId);
        _assignments.Add(assignment);
        var service = new MyAssignmentsService(_courses, _assignments, new FixedClock(Now));

        var result = (await service.GetForStudentAsync("ana")).Value!;

        return result.Single().Availability;
    }

    [Test]
    public async Task Availability_IsAvailable_BetweenStartAndDeadline()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", Now.AddDays(-1), Now.AddDays(1), 3, AssignmentScope.Course);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.Available));
    }

    [Test]
    public async Task Availability_IsNotStarted_BeforeAvailableFrom()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", Now.AddMinutes(1), Now.AddDays(1), 3, AssignmentScope.Course);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.NotStarted));
    }

    [Test]
    public async Task Availability_IsExpired_AfterDeadline()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddMinutes(-1), 3, AssignmentScope.Course);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.Expired));
    }

    // Pravilo tima 15: dodela koja dozvoljava start posle roka ostaje dostupna.
    [Test]
    public async Task Availability_FollowsAllowStartAfterDeadline()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddMinutes(-1), 3, AssignmentScope.Course,
            allowStartAfterDeadline: true);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.Available));
    }

    // ASN-10 granica (pravilo tima 15 u Assignment.GetAvailability): rok važi zaključno,
    // u tačnom trenutku roka dodela je još dostupna. Promena granice obara ovaj test.
    [Test]
    public async Task Availability_AtExactDeadlineMoment_IsStillAvailable()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now, 3, AssignmentScope.Course);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.Available));
    }

    // ASN-10 granica: u tačnom trenutku početka dostupnosti dodela je već dostupna.
    [Test]
    public async Task Availability_AtExactAvailableFromMoment_IsAvailable()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", Now, Now.AddDays(1), 3, AssignmentScope.Course);

        Assert.That(await AvailabilityAtNowAsync(a), Is.EqualTo(AssignmentAvailability.Available));
    }

    // ASN-06 granica: i individualni rok važi zaključno sa svojim tačnim trenutkom.
    [Test]
    public async Task Availability_AtExactIndividualDeadline_IsStillAvailable()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddMinutes(-1), 3, AssignmentScope.Course);
        var deadlines = new FakeDeadlineExtensionStore();
        deadlines.Extend(a, "ana", Now);
        _courses.Enroll("ana", "oib");
        _assignments.Add(a);
        var service = new MyAssignmentsService(_courses, _assignments, new FixedClock(Now), deadlines);

        var view = (await service.GetForStudentAsync("ana")).Value!.Single();

        Assert.That(view.Availability, Is.EqualTo(AssignmentAvailability.Available));
        Assert.That(view.DueAtUtc, Is.EqualTo(Now));
    }

        // ASN-02 i ASN-10 (dogovor sa Strahinjom): arhivirana dodela se ne prikazuje,
    // pa student nikad ne dobija status Archived.
    [Test]
    public async Task Availability_ArchivedAssignment_IsNotInList()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddDays(1), 3, AssignmentScope.Course,
            status: AssignmentStatus.Archived);
        _courses.Enroll("ana", a.CourseId);
        _assignments.Add(a);
        var service = new MyAssignmentsService(_courses, _assignments, new FixedClock(Now));

        var result = (await service.GetForStudentAsync("ana")).Value!;

        Assert.That(result, Is.Empty);
    }

    // Pozitivan (ASN-06): sa individualnim rokom, dodela posle opsteg roka je i dalje dostupna,
    // a student vidi svoj rok.
    [Test]
    public async Task IndividualDeadline_KeepsAssignmentAvailable_AndShowsOwnDeadline()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddMinutes(-1), 3, AssignmentScope.Course);
        var deadlines = new FakeDeadlineExtensionStore();
        deadlines.Extend(a, "ana", Now.AddDays(2));
        _courses.Enroll("ana", "oib");
        _assignments.Add(a);
        var service = new MyAssignmentsService(_courses, _assignments, new FixedClock(Now), deadlines);

        var view = (await service.GetForStudentAsync("ana")).Value!.Single();

        Assert.That(view.Availability, Is.EqualTo(AssignmentAvailability.Available));
        Assert.That(view.DueAtUtc, Is.EqualTo(Now.AddDays(2)));
    }

    // Negativan (ASN-06): produzenje drugog studenta ne vazi za Anu.
    [Test]
    public async Task OtherStudentsExtension_DoesNotApply()
    {
        var a = new Assignment(Guid.NewGuid(), "oib", "rev-1", null, Now.AddMinutes(-1), 3, AssignmentScope.Course);
        var deadlines = new FakeDeadlineExtensionStore();
        deadlines.Extend(a, "marko", Now.AddDays(2));
        _courses.Enroll("ana", "oib");
        _assignments.Add(a);
        var service = new MyAssignmentsService(_courses, _assignments, new FixedClock(Now), deadlines);

        var view = (await service.GetForStudentAsync("ana")).Value!.Single();

        Assert.That(view.Availability, Is.EqualTo(AssignmentAvailability.Expired));
        Assert.That(view.DueAtUtc, Is.EqualTo(a.DueAtUtc));
    }
        // ASN-05: uz servis tima 13 student vidi dodele za ceo kurs i za svoju grupu,
    // a dodelu tudje grupe ne vidi (i tim 13 je belezi kao sakrivenu).
    [Test]
    public async Task Groups_StudentSeesOwnGroup_NotOtherGroup()
    {
        var courseWide = NewAssignment("oib");
        var ownGroup = GroupAssignment("oib", "grupa-a");
        var otherGroup = GroupAssignment("oib", "grupa-b");
        _courses.Enroll("ana", "oib");
        _assignments.Add(courseWide, ownGroup, otherGroup);

        var enrollment = new FakeEnrollmentCheck();
        enrollment.Enroll("ana", "oib");
        var groups = new FakeGroupMembership();
        groups.AddMember("ana", "oib", "grupa-a");
        var log = new FakeVisibilityLog();
        var visibility = new VisibleAssignmentsService(_assignments, enrollment, groups, log);
        var service = new MyAssignmentsService(_courses, _assignments, visibility: visibility);

        var result = (await service.GetForStudentAsync("ana")).Value!;

        Assert.That(
            result.Select(v => v.AssignmentId),
            Is.EquivalentTo(new[] { courseWide.Id, ownGroup.Id }));
        Assert.That(log.Hidden, Is.EqualTo(new[] { otherGroup.Id }));
    }

    // Negativan (ASN-05): bez servisa tima 13 grupne dodele se ne prikazuju (fail closed).
    [Test]
    public async Task Groups_WithoutVisibilityCheck_GroupAssignmentsAreHidden()
    {
        var courseWide = NewAssignment("oib");
        _courses.Enroll("ana", "oib");
        _assignments.Add(courseWide, GroupAssignment("oib", "grupa-a"));

        var result = (await _service.GetForStudentAsync("ana")).Value!;

        Assert.That(
            result.Select(v => v.AssignmentId),
            Is.EqualTo(new[] { courseWide.Id }));
    }
    
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Assignment NewAssignment(string courseId)
        => new(
            Guid.NewGuid(),
            courseId,
            "rev-1",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            Platform.Assignments.Domain.Enums.AssignmentScope.Course);
    
    private static Assignment GroupAssignment(string courseId, string groupId)
        => new(
            Guid.NewGuid(),
            courseId,
            "rev-1",
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(7),
            3,
            AssignmentScope.Group,
            groupId: groupId);            
}