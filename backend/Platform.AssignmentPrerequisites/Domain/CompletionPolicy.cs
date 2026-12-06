using Platform.AssignmentPrerequisites.Contracts;

namespace Platform.AssignmentPrerequisites.Domain;

// ASN-07: pravilo „urađeno“ (O1–O7). Ne baca izuzetke: kad nešto nije u redu, odgovor je
// „nije urađeno“, pa zadatak ostaje zaključan (fail closed), a zahtev ne puca.
public static class CompletionPolicy
{
    public static bool CountsAsDone(
        AttemptOutcomeSnapshot? attempt,
        CompletionRequirement requirement)
    {
        if (attempt is null)
        {
            return false;
        }

        if (attempt.AttemptState != AttemptState.Completed)
        {
            return false;
        }

        if (attempt.EvaluationStatus != EvaluationStatus.Completed)
        {
            return false;
        }

        return attempt.EvaluationOutcome switch
        {
            EvaluationOutcome.Passed => true,
            EvaluationOutcome.Partial => requirement == CompletionRequirement.PassedOrPartial,
            _ => false
        };
    }

    public static bool IsSatisfied(
        string? studentId,
        AssignmentPrerequisite? prerequisite,
        IEnumerable<AttemptOutcomeSnapshot>? attempts)
    {
        // Neispravan student, preduslov ili izvor pokušaja: preduslov se ne smatra ispunjenim.
        if (!Identifiers.IsValidPrincipalId(studentId) || prerequisite is null || attempts is null)
        {
            return false;
        }

        return attempts.Any(attempt =>
            attempt is not null &&
            string.Equals(attempt.StudentId, studentId, StringComparison.Ordinal) &&
            attempt.AssignmentId == prerequisite.RequiredAssignmentId &&
            CountsAsDone(attempt, prerequisite.CompletionRequirement));
    }

    public static IReadOnlyList<Guid> FindMissing(
        string? studentId,
        IEnumerable<AssignmentPrerequisite?>? prerequisites,
        IReadOnlyCollection<AttemptOutcomeSnapshot>? attempts)
    {
        if (prerequisites is null)
        {
            return [];
        }

        // Za neispravan ID studenta IsSatisfied vraća false, pa su svi preduslovi „nedostajući“
        // i zadatak ostaje zaključan.
        return prerequisites
            .OfType<AssignmentPrerequisite>()
            .Where(prerequisite => !IsSatisfied(studentId, prerequisite, attempts))
            .Select(prerequisite => prerequisite.RequiredAssignmentId)
            .Distinct()
            .OrderBy(id => id)
            .ToList();
    }
}
