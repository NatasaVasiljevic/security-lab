using Platform.AssignmentOverview.Contracts;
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
// P2 (Dimitrije): zakljucanost racuna ceo skup preduslova, ali u odgovor idu samo ID-jevi dodela iz
// studentove ASN-02 liste (IMyAssignmentsService), isto pravilo kao AssignmentLockService za prikaz.
// P1b (nalaz Kristine Pavlovic): nepostojeca dodela, dodela koju student ne vidi i dodela bez prava pokretanja
// daju isti access_denied, da odgovor ne otkrije da dodela postoji.
public sealed class GuardedStartAttemptService
{
    private readonly IAssignmentRepository _assignments;
    private readonly IStartAttemptAuthorization _authorization;
    private readonly AssignmentLookupService _visibility;
    private readonly IMyAssignmentsService _studentAssignments;
    private readonly IAssignmentPrerequisiteGate _gate;
    private readonly StartAttemptService _inner;
 
    public GuardedStartAttemptService(
        IAssignmentRepository assignments,
        IStartAttemptAuthorization authorization,
        AssignmentLookupService visibility,
        IMyAssignmentsService studentAssignments,
        IAssignmentPrerequisiteGate gate,
        StartAttemptService inner)
    {
        _assignments = assignments;
        _authorization = authorization;
        _visibility = visibility;
        _studentAssignments = studentAssignments;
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
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AccessDenied);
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
            return StartAttemptResult.Failed(PrerequisiteReasonCodes.AccessDenied);
        }

        var check = await _gate.CheckAsync(studentId, visible, cancellationToken);
 
        if (!check.IsUnlocked)
        {
            return check.ReasonCode is null || check.ReasonCode == PrerequisiteReasonCodes.NotMet
                ? StartAttemptResult.NotMet(
                    await VisibleOnlyAsync(studentId, check.MissingAssignmentIds, cancellationToken))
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

    // P2: menja samo sta se otkriva, ne i odluku. Dodela ostaje zakljucana i kad su svi preduslovi skriveni.
    // Skriveni, arhivirani i nepostojeci preduslovi nisu u ASN-02 listi, pa se ne navode.
    // Lista se trazi jednom (ne po preduslovu) i samo kad je dodela zakljucana.
    // Ako lista nije dostupna, ne navodi se nijedan ID (fail closed za otkrivanje).
    private async ValueTask<IReadOnlyList<Guid>> VisibleOnlyAsync(
        string studentId,
        IReadOnlyList<Guid> missing,
        CancellationToken cancellationToken)
    {
        if (missing.Count == 0)
        {
            return Array.Empty<Guid>();
        }

        var list = await _studentAssignments.GetForStudentAsync(studentId, cancellationToken);

        if (!list.IsSuccess || list.Value is null)
        {
            return Array.Empty<Guid>();
        }

        var visibleIds = list.Value.Select(a => a.AssignmentId).ToHashSet();

        return missing.Where(visibleIds.Contains).ToList();
    }
}