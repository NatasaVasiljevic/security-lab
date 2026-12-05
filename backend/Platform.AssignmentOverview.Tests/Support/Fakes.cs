using NUnit.Framework;
using Platform.AssignmentOverview.Contracts;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.Results;
using Platform.Assignments.Application;

namespace Platform.AssignmentOverview.Tests.Support;

// ASN-02 TIM 16
// Lazni pomocnici za testove, umesto pravih modula drugih timova.

// Glumi modul za clanstva (tim 10): vraca kurseve koje mu zadamo.
internal sealed class FakeStudentCourseReader : IStudentCourseReader
{
    private readonly Dictionary<string, string[]> _enrollments = new();

    public void Enroll(string studentId, params string[] courseIds)
    {
        _enrollments[studentId] = courseIds;
    }

    public ValueTask<IReadOnlyCollection<string>> GetActiveCourseIdsAsync(
        string studentId,
        CancellationToken cancellationToken = default)
    {
        if (_enrollments.TryGetValue(studentId, out string[]? courses))
        {
            return ValueTask.FromResult<IReadOnlyCollection<string>>(courses);
        }

        return ValueTask.FromResult<IReadOnlyCollection<string>>(Array.Empty<string>());
    }
}
// Glumi repozitorijum dodela (tim 15): vraca dodele koje mu zadamo.
internal sealed class FakeAssignmentRepository : IAssignmentRepository
{
    private readonly List<Assignment> _items = new();

    // Kad je true, vraca SVE dodele, i sa kurseva koji nisu trazeni.
    // Tako glumimo gresku u tudjem modulu i proveravamo odbranu u dubinu.
    public bool ReturnAllCourses { get; set; }

    public void Add(params Assignment[] assignments)
    {
        _items.AddRange(assignments);
    }

    public ValueTask<IReadOnlyList<Assignment>> GetForCoursesAsync(
        IReadOnlyCollection<string> courseIds,
        CancellationToken cancellationToken = default)
    {
        List<Assignment> result = ReturnAllCourses
            ? _items.ToList()
            : _items.Where(a => courseIds.Contains(a.CourseId)).ToList();

        return ValueTask.FromResult<IReadOnlyList<Assignment>>(result);
    }

    // Ostale metode interfejsa servis ne koristi, ali moraju postojati.
    public ValueTask<Assignment?> GetByIdAsync(
        Guid assignmentId, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_items.FirstOrDefault(a => a.Id == assignmentId));

    public ValueTask AddAsync(
        Assignment assignment, CancellationToken cancellationToken = default)
    {
        _items.Add(assignment);
        return ValueTask.CompletedTask;
    }

    public ValueTask UpdateAsync(
        Assignment assignment, CancellationToken cancellationToken = default)
        => ValueTask.CompletedTask;
}

// Glumi skladiste individualnih rokova (tim 15, ASN-06): vraca produzenja koja mu zadamo.
internal sealed class FakeDeadlineExtensionStore : IDeadlineExtensionStore
{
    private readonly Dictionary<(Guid, string), StudentDeadlineOverride> _items = new();

    public void Extend(Assignment assignment, string studentId, DateTimeOffset newDueAtUtc)
    {
        var created = StudentDeadlineOverride.Create(
            assignment.Id,
            studentId,
            newDueAtUtc,
            assignment.DueAtUtc,
            "nastavnik-1",
            newDueAtUtc.AddDays(-5));
        if (created is not Result<StudentDeadlineOverride, OverrideCreationError>.Success success)
        {
            Assert.Fail($"Neispravno produzenje u testu: {created}");
            return;
        }
        _items[(assignment.Id, studentId)] = success.Value;
    }

    public ValueTask<StudentDeadlineOverride?> GetAsync(
        Guid assignmentId,
        string studentId,
        CancellationToken cancellationToken = default)
    {
        _items.TryGetValue((assignmentId, studentId), out StudentDeadlineOverride? value);
        return ValueTask.FromResult(value);
    }

    // Servis samo cita rokove; cuvanje mora da postoji jer ga ugovor trazi.
    public ValueTask<DeadlineSaveOutcome> SaveAsync(
        StudentDeadlineOverride deadlineOverride,
        DeadlineExtensionAuditEntry auditEntry,
        CancellationToken cancellationToken = default)
    {
        _items[(deadlineOverride.AssignmentId, deadlineOverride.StudentId)] = deadlineOverride;
        return ValueTask.FromResult(DeadlineSaveOutcome.Saved);
    }
}

// Glumi proveru upisa (koristi je servis tima 13): student je upisan na kurseve koje mu zadamo.
internal sealed class FakeEnrollmentCheck : ICourseEnrollmentCheck
{
    private readonly HashSet<(string, string)> _enrolled = new();

    public void Enroll(string studentId, string courseId) => _enrolled.Add((studentId, courseId));

    public ValueTask<bool> IsActiveStudentAsync(
        string studentId,
        string courseId,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_enrolled.Contains((studentId, courseId)));
}

// Glumi clanstvo u grupama (tim 13, ASN-05): student je clan grupa koje mu zadamo.
internal sealed class FakeGroupMembership : IGroupMembership
{
    private readonly HashSet<(string, string, string)> _members = new();

    public void AddMember(string studentId, string courseId, string groupId)
        => _members.Add((studentId, courseId, groupId));

    public ValueTask<bool> IsGroupMemberAsync(
        string studentId,
        string courseId,
        string groupId,
        CancellationToken cancellationToken = default)
        => ValueTask.FromResult(_members.Contains((studentId, courseId, groupId)));
}

// Glumi log sakrivenih dodela (tim 13): samo pamti ID-jeve sakrivenih dodela.
internal sealed class FakeVisibilityLog : IAssignmentVisibilityLog
{
    public List<Guid> Hidden { get; } = new();

    public ValueTask RecordHiddenAsync(
        string studentId,
        Guid assignmentId,
        string reasonCode,
        CancellationToken cancellationToken = default)
    {
        Hidden.Add(assignmentId);
        return ValueTask.CompletedTask;
    }
}