namespace Platform.LabVisibility.Domain;

// #323: svi kodovi očekivanih grešaka modula na jednom mestu.
// Kod je stabilan i bez tajni: nikad ne sadrži tekst odgovora, ključa ni poruku izuzetka.
// Vrednosti key.* su deo HTTP ugovora (docs/contracts/LabVisibility-KT2.md) i ne menjaju se.
public static class LabVisibilityErrorCodes
{
    // Javni sadržaj laboratorije (LabPublicContent, PublicTask).
    public const string MissingLabId = "lab.missing_id";
    public const string MissingCourseId = "lab.missing_course";
    public const string MissingAuthorId = "lab.missing_author";
    public const string UnknownState = "lab.unknown_state";
    public const string MissingTitle = "lab.missing_title";
    public const string MissingGoal = "lab.missing_goal";
    public const string InvalidTask = "lab.invalid_task";
    public const string MissingTaskId = "lab.missing_task_id";
    public const string DuplicateTaskId = "lab.duplicate_task_id";
    public const string NegativeTaskOrder = "lab.negative_order";
    public const string MissingTaskText = "lab.missing_task_text";
    public const string EmptyOption = "lab.empty_option";

    // Stanje laboratorije.
    public const string LabNotFound = "lab.not_found";
    // T27: stanje se promenilo između provere i upisa (npr. objava tokom upisa ključa).
    public const string StateChanged = "lab.state_changed";

    // Evaluator ključ (EvaluatorKey, SaveEvaluatorKey). Vrednosti su iz HTTP ugovora.
    public const string UnknownTask = "key.unknown_task";
    public const string MissingTask = "key.missing_task";
    public const string DuplicateTask = "key.duplicate_task";
    public const string EmptyAnswer = "key.empty_answer";
    public const string AnswerTooLong = "key.answer_too_long";
    // Ključ i sadržaj nove laboratorije nisu za istu laboratoriju (LabVisibilityDemoSeed.AddLabWithKey).
    public const string KeyLabMismatch = "key.lab_mismatch";

    // Objava (ApplyLabPublication).
    public const string UnknownPublicationStatus = "publication.unknown_status";

    // Zavisnosti na granici modula (tehnička greška zavisnosti postaje rezultat).
    public const string MembershipUnavailable = "membership.unavailable";
    public const string AuditUnavailable = "audit.unavailable";
    public const string UnknownAuditAction = "audit.unknown_action";
    // Baza nije dostupna (veza, timeout, greška upisa); HTTP 503 bez detalja. Greška pre potvrde transakcije
    // ostavlja stari ključ; prekid tokom potvrde ima nepoznat ishod, a ponovljen upis zamenjuje ceo ključ.
    public const string StorageUnavailable = "storage.unavailable";
}
