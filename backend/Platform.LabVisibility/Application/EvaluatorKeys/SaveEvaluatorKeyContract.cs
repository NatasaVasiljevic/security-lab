using Platform.Access.Domain.Models;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Application.EvaluatorKeys;

// KT2 ugovor za upis evaluator ključa (AUT-04).
// Implementira Gajić (kartica 5), kontroler PUT /api/labs/{id}/evaluator-key piše Stojanović (kartica 6),
// a ekran Ferjuc (kartica 8). JSON oblik: docs/contracts/LabVisibility-KT2.md.

// Jedan odgovor iz zahteva. ToString nikad ne ispisuje odgovor (AUT-04, AUD-03).
public sealed record EvaluatorKeyAnswerInput(string TaskId, string ExpectedAnswer)
{
    public override string ToString() =>
        $"EvaluatorKeyAnswerInput {{ TaskId = {TaskId}, ExpectedAnswer = [REDACTED] }}";
}

public sealed record SaveEvaluatorKeyCommand(Guid LabId, IReadOnlyList<EvaluatorKeyAnswerInput> Answers)
{
    public override string ToString() =>
        $"SaveEvaluatorKeyCommand {{ LabId = {LabId}, Answers = [REDACTED x{Answers?.Count ?? 0}] }}";
}

public enum SaveEvaluatorKeyOutcome
{
    // 204, bez tela.
    Saved,

    // 401: zahtev bez identiteta.
    Unauthenticated,

    // 404: odbijeno ili nepostojeće izgledaju isto.
    NotFound,

    // 409: laboratorija je objavljena ili arhivirana, ključ se više ne menja.
    Published,

    // 400: ključ ne prolazi validaciju; telo nosi samo ErrorCode, nikad poslat odgovor.
    Invalid,

    // 503: skladište trenutno nije dostupno (ADR-004); telo nosi samo kod. Upis treba ponoviti:
    // ako je pao pre potvrde transakcije, stari ključ je ostao; ako je pao tokom potvrde, ishod je nepoznat.
    Unavailable
}

// Kodovi greške za Invalid. Klijent dobija samo kod, nikad tekst odgovora.
// Vrednosti dolaze iz LabVisibilityErrorCodes (#323: kodovi na jednom mestu).
public static class SaveEvaluatorKeyErrors
{
    public const string UnknownTask = LabVisibilityErrorCodes.UnknownTask;
    public const string MissingTask = LabVisibilityErrorCodes.MissingTask;
    public const string DuplicateTask = LabVisibilityErrorCodes.DuplicateTask;
    public const string EmptyAnswer = LabVisibilityErrorCodes.EmptyAnswer;
    public const string AnswerTooLong = LabVisibilityErrorCodes.AnswerTooLong;
}

public sealed record SaveEvaluatorKeyResult(SaveEvaluatorKeyOutcome Outcome, string? ErrorCode = null);

public interface ISaveEvaluatorKey
{
    // subject dolazi iz sesije (LabCaller), nikad iz tela zahteva.
    ValueTask<SaveEvaluatorKeyResult> ExecuteAsync(
        SaveEvaluatorKeyCommand command,
        SubjectRef? subject,
        string correlationId,
        CancellationToken cancellationToken = default);
}
