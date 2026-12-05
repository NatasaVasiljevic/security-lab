using Platform.AssignmentPrerequisites.Domain;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
 
namespace Platform.AssignmentOverview.Prerequisites;
 
// ASN-07 TIM 16
// Omotac oko StartAttemptService (tim 15), koji ne menjamo. Redosled provera:
//   1. dodela postoji, 2. student ima pravo da pokrene (autorizacija),
//   3. preduslovi su ispunjeni, 4. tek onda poziv tudjeg servisa.
// Autorizacija ide PRE preduslova, da student koji nema pristup ne sazna sta je zakljucano.
// P1 (Dimitrije): pod autorizacijom se podrazumeva i vidljivost dodele (upis i grupa, ASN-05),
// preko AssignmentLookupService tima 13. Dodela koju student ne vidi daje isti odgovor kao
// nepostojeca, a preduslovi i ishodi se tada ne citaju.
public sealed class GuardedStartAttemptService
{
    private readonly IAssignmentRepository _assignments;
    private readonly IStartAttemptAuthorization _authorization;
    private readonly AssignmentLookupService _visibility;
    private readonly IAssignmentPrerequisiteGate _gate;
    private readonly StartAttemptService _inner;
 
    public GuardedStartAttemptService(
        IAssignmentRepository assignments,
        IStartAttemptAuthorization authorization,
        AssignmentLookupService visibility,
        IAssignmentPrerequisiteGate gate,
        StartAttemptService inner)
    {
        _assignments = assignments;
        _authorization = authorization;
        _visibility = visibility;
        _gate = gate;
        _inner = inner;
    }
 
    public async ValueTask<StartAttemptResult> StartAttemptAsync(
        Guid assignmentId,
        string studentId,
        Guid requestId,
        CancellationToken cancellationToken = default)
    {
        var assignment = await _assignments.GetByIdAsync(assignmentId, cancellationToken);
 
        if (assignment == null)
        {
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AssignmentNotFound);
        }
 
        if (string.IsNullOrWhiteSpace(studentId))
        {
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AccessDenied);
        }
 
        if (!await _authorization.CanStartAsync(
            studentId,
            assignment.Id,
            assignment.CourseId,
            cancellationToken))
        {
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AccessDenied);
        }

        // Isti kod kao u AssignmentPrerequisiteGate; provera je pomerena ovde jer bi
        // AssignmentLookupService nevalidan ID tiho pretvorio u "dodela ne postoji".
        if (!Identifiers.IsValidPrincipalId(studentId))
        {
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.InvalidStudent);
        }

        // P1: upis i grupa (ASN-05) pre preduslova. Greska u proveri clanstva je odbijanje (fail closed),
        // a otkazivanje (OperationCanceledException) prolazi napolje.
        var visible = await _visibility.GetVisibleByIdAsync(assignment.Id, studentId, cancellationToken);

        if (visible == null)
        {
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AssignmentNotFound);
        }

        var check = await _gate.CheckAsync(studentId, visible, cancellationToken);
 
        if (!check.IsUnlocked)
        {
            return check.ReasonCode is null || check.ReasonCode == PrerequisiteReasonCodes.NotMet
                ? StartAttemptResult.NotMet(check.MissingAssignmentIds)
                : StartAttemptResult.Failed(check.ReasonCode);
        }
 
        // Izuzeci iz tudjeg StartAttemptService (npr. dodela jos nije dostupna) prolaze netaknuti.
        var attemptId = await _inner.StartAttemptAsync(
            assignmentId,
            studentId,
            requestId,
            cancellationToken);

        return StartAttemptResult.Started(attemptId);
    }
}