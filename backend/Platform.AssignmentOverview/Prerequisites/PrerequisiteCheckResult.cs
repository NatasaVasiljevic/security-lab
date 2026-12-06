namespace Platform.AssignmentOverview.Prerequisites;
 
// ASN-07 TIM 16
// Format kao reasonCode u Audit katalogu: ^[a-z][a-z0-9_]{0,31}$
public static class PrerequisiteReasonCodes
{
    public const string NotMet = "prerequisite_not_met";
    public const string InvalidStudent = "invalid_student";
    public const string InvalidAssignment = "invalid_assignment";
    public const string AssignmentNotFound = "assignment_not_found";
    public const string AccessDenied = "access_denied";
    // Izvori preduslova ili pokusaja nisu dostupni; start se odbija (fail closed, API 503).
    public const string Unavailable = "prerequisites_unavailable";
}
 
// ASN-07 TIM 16
// Ishod provere preduslova za jednu dodelu. Ovo koristi i prikaz "zakljucano":
// isLocked = !IsUnlocked, missingAssignmentIds = MissingAssignmentIds.
// Sadrzi samo ID-jeve zadataka koji fale, nikakve skrivene kriterijume.
public sealed record PrerequisiteCheckResult(
    bool IsUnlocked,
    IReadOnlyList<Guid> MissingAssignmentIds,
    string? ReasonCode)
{
    public static PrerequisiteCheckResult Unlocked { get; } =
        new(true, Array.Empty<Guid>(), null);
 
    public static PrerequisiteCheckResult Locked(IReadOnlyList<Guid> missing) =>
        new(false, missing, PrerequisiteReasonCodes.NotMet);
 
    // Provera nije mogla da se uradi (npr. nevalidan student). Uvek zakljucano.
    public static PrerequisiteCheckResult Denied(string reasonCode) =>
        new(false, Array.Empty<Guid>(), reasonCode);
}

// ASN-07 TIM 16
// Ishod pokretanja pokusaja. Ocekivane greske se vracaju kao vrednost, ne bacaju se.
// Sadrzi samo kod razloga i ID-jeve zadataka koji fale, nikakve tudje podatke.
public sealed record StartAttemptResult(
    Guid? AttemptId,
    string? ReasonCode,
    IReadOnlyList<Guid> MissingAssignmentIds)
{
    public bool IsStarted => AttemptId.HasValue;

    public static StartAttemptResult Started(Guid attemptId) =>
        new(attemptId, null, Array.Empty<Guid>());

    public static StartAttemptResult Failed(string reasonCode) =>
        new(null, reasonCode, Array.Empty<Guid>());

    public static StartAttemptResult NotMet(IReadOnlyList<Guid> missing) =>
        new(null, PrerequisiteReasonCodes.NotMet, missing);
}