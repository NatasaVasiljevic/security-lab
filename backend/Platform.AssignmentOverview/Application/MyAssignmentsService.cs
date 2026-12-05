using Platform.AssignmentOverview.Contracts;
using Platform.AssignmentOverview.Domain;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.Enums;

namespace Platform.AssignmentOverview.Application;

// ASN-02 TIM 16
// Kriterijum prihvatanja: "Student vidi samo aktivne dodele svojih kurseva."
// KT1 verzija: samo dodele sa kurseva na koje je student aktivno upisan.
// Sledece (Sprint 2): bez arhiviranih, isteklih, otkazanih i duplikata.
public sealed class MyAssignmentsService : IMyAssignmentsService
{
    private readonly IStudentCourseReader _courses;
    private readonly IAssignmentRepository _assignments;
    private readonly TimeProvider _clock;

    // ASN-06 (tim 15): individualni rok studenta. Opciono dok ne postoji prava implementacija.
    private readonly IDeadlineExtensionStore? _deadlines;


    public MyAssignmentsService(
        IStudentCourseReader courses,
        IAssignmentRepository assignments,
        TimeProvider? clock = null,
        IDeadlineExtensionStore? deadlines = null)
    {
        _courses = courses;
        _assignments = assignments;
        _clock = clock ?? TimeProvider.System;
        _deadlines = deadlines;
    }

    public async ValueTask<OverviewResult<IReadOnlyList<StudentAssignmentView>>> GetForStudentAsync(
        string studentId,
        CancellationToken cancellationToken = default)
    {
        // 1. Prazan ID studenta se odbija.
        if (string.IsNullOrWhiteSpace(studentId))
        {
            return OverviewResult<IReadOnlyList<StudentAssignmentView>>.InvalidStudent();
        }

        // 2. Kursevi na kojima je student aktivno upisan.
        IReadOnlyCollection<string> courseIds =
            await _courses.GetActiveCourseIdsAsync(studentId, cancellationToken);

        // 3. Nije upisan nigde: prazna lista.
        if (courseIds.Count == 0)
        {
            return OverviewResult<IReadOnlyList<StudentAssignmentView>>.Success(Array.Empty<StudentAssignmentView>());
        }

        var allowedCourses = new HashSet<string>(courseIds);

        // Pravilo protiv duplikata (ASN-20): pamtimo ID-jeve vec dodatih dodela.
        var seen = new HashSet<Guid>();

        // 4. Dodele za te kurseve (modul tima 15).
        IReadOnlyList<Assignment> assignments =
            await _assignments.GetForCoursesAsync(allowedCourses, cancellationToken);

        var result = new List<StudentAssignmentView>();

        // ASN-10: jedan serverski trenutak za celu listu; sat pregledača se ne koristi (OPS-09).
        DateTimeOffset now = _clock.GetUtcNow();

        foreach (Assignment assignment in assignments)
        {
            // 5. Odbrana u dubinu: dodela sa tudjeg kursa se odbacuje.
            if (!allowedCourses.Contains(assignment.CourseId))
            {
                continue;
            }
            // 5a. Samo aktivne dodele. Arhivirane se ne prikazuju;
            // otkazana dodela je takodje Archived (ASN-09 ne radi nijedan tim).
            if (assignment.Status != AssignmentStatus.Active)
            {
                continue;
            }

            
            // 5b. Ista dodela se prikazuje samo jednom.
            if (!seen.Add(assignment.Id))
            {
                continue;
            }

                        // 5c. Individualni rok studenta (ASN-06, tim 15), ako postoji.
            DateTimeOffset? individualDueAtUtc = null;
            if (_deadlines is not null)
            {
                StudentDeadlineOverride? extension =
                    await _deadlines.GetAsync(assignment.Id, studentId, cancellationToken);
                individualDueAtUtc = extension?.DueAtUtc;
            }

            // 6. Samo polja koja student sme da vidi.
            result.Add(new StudentAssignmentView(
                assignment.Id,
                assignment.CourseId,
                assignment.PublishedLabRevisionId,
                assignment.AvailableFromUtc,
                // Student vidi svoj rok: kasniji od opsteg i individualnog (pravilo tima 15).
                assignment.GetEffectiveDueAtUtc(individualDueAtUtc),
                assignment.MaxAttempts,
                // ASN-10: dostupnost po pravilu tima 15, uz individualni rok.
                assignment.GetAvailability(now, individualDueAtUtc)));
        }

        return OverviewResult<IReadOnlyList<StudentAssignmentView>>.Success(result);
    }
}