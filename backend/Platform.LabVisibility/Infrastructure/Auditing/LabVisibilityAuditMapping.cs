using System.Text;
using System.Text.RegularExpressions;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;

namespace Platform.LabVisibility.Infrastructure.Auditing;

// Prevodi naš LabVisibilityAuditEvent u zapis AUD modula (lab.visibility.accessed).
// Događaj nema polje za sadržaj, pa ni zapis ne može da ga dobije (AUD-03).
public static partial class LabVisibilityAuditMapping
{
    // Pravilo AUD modula za correlation ID: 1–64 znaka, slova, cifre, '-', '_', '.'.
    // \z, ne $: sa $ bi vrednost sa završnim \n prošla, a AuditDraftValidator bi je odbio.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex ValidCorrelationId();

    // Samo radnje iz LabVisibilityActions.Audited idu u AUD. Nepoznata radnja se ne upisuje, ni kao tekst (AUD-03).
    private static readonly HashSet<string> KnownActions = new(LabVisibilityActions.Audited, StringComparer.Ordinal);

    // Fiksno mapiranje poznatih ishoda modula na ishod AUD-a i reasonCode.
    // U zapis nikad ne ide tekst ishoda koji je poslao kod: oblik stringa ne garantuje da ne nosi poverljiv podatak.
    private static readonly Dictionary<string, (AuditOutcome Outcome, string? ReasonCode)> KnownOutcomes =
        new(StringComparer.Ordinal)
        {
            ["allow"] = (AuditOutcome.Success, null),
            ["allowed"] = (AuditOutcome.Success, null),
            ["saved"] = (AuditOutcome.Success, null),
            ["deny"] = (AuditOutcome.Denied, ReasonCodes.Forbidden),
            ["denied"] = (AuditOutcome.Denied, ReasonCodes.Forbidden),
            ["unauthenticated"] = (AuditOutcome.Denied, ReasonCodes.Unauthenticated),
            ["published"] = (AuditOutcome.Denied, ReasonCodes.LabPublished),
            ["not_found"] = (AuditOutcome.Failure, ReasonCodes.NotFound),
            ["invalid"] = (AuditOutcome.Failure, ReasonCodes.Invalid),
            // ADR-004: upis nije izvršen jer baza nije dostupna.
            ["unavailable"] = (AuditOutcome.Failure, ReasonCodes.Unavailable),

            // AUT-07-2: odbijena promena stanja objave (ApplyLabPublication). Denied, jer je pokušaj odbijen pravilom.
            ["key_incomplete"] = (AuditOutcome.Denied, ReasonCodes.KeyIncomplete),
            ["invalid_transition"] = (AuditOutcome.Denied, ReasonCodes.InvalidTransition),
            ["state_changed"] = (AuditOutcome.Denied, ReasonCodes.StateChanged)
        };

    public static class ReasonCodes
    {
        public const string Forbidden = "forbidden";
        public const string Unauthenticated = "unauthenticated";
        public const string LabPublished = "lab_published";
        public const string NotFound = "not_found";
        public const string Invalid = "invalid";
        public const string Unavailable = "unavailable";
        public const string KeyIncomplete = "key_incomplete";
        public const string InvalidTransition = "invalid_transition";
        public const string StateChanged = "state_changed";
        public const string UnknownOutcome = "unknown_outcome";
    }

    public static bool IsKnownAction(string? action) => action is not null && KnownActions.Contains(action);

    // Uspešan studentski prikaz ne ide u trajni audit, samo u aplikacioni log (obim, D6).
    public static bool IsSuccessfulStudentView(LabVisibilityAuditEvent auditEvent) =>
        auditEvent.Action == LabVisibilityActions.StudentView
        && MapOutcome(auditEvent.Outcome).Outcome == AuditOutcome.Success;

    // courseId dolazi samo iz pouzdanog izvora (LabPublicContent.CourseId), nikad iz zahteva;
    // null kad laboratorija nije poznata.
    // #323: nepoznata radnja je očekivan neuspeh (Failure), ne izuzetak. Kod ne sadrži vrednost radnje.
    public static LabVisibilityResult<AuditEventDraft> ToDraft(LabVisibilityAuditEvent auditEvent, Guid? courseId = null)
    {
        if (!IsKnownAction(auditEvent.Action))
        {
            return new LabVisibilityResult<AuditEventDraft>.Failure(LabVisibilityErrorCodes.UnknownAuditAction);
        }

        var (outcome, reasonCode) = MapOutcome(auditEvent.Outcome);

        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["action"] = auditEvent.Action,
            ["laboratoryId"] = auditEvent.LabId.ToString()
        };

        if (reasonCode is not null)
        {
            details["reasonCode"] = reasonCode;
        }

        return new LabVisibilityResult<AuditEventDraft>.Success(new AuditEventDraft(
            AuditEventTypes.LabVisibilityAccessed,
            outcome,
            CourseId: courseId,
            Details: details));
    }

    // Akter je subjekat koji je naš kod već dobio iz sesije ili od odluke o pristupu, nikad iz zahteva.
    public static AuditContext ToContext(LabVisibilityAuditEvent auditEvent)
    {
        var actor = auditEvent.ActorId switch
        {
            null => AuditActor.Anonymous,
            EvaluatorPrincipal.Id => AuditActor.ForService(EvaluatorPrincipal.ServiceActorId),
            PublicationSyncPrincipal.Id => AuditActor.ForService(PublicationSyncPrincipal.ServiceActorId),
            var id when Guid.TryParse(id, out var userId) && userId != Guid.Empty => AuditActor.ForUser(userId),
            // Subjekat koji nije ni korisnik ni evaluator: zapis bez identiteta, nikad tuđi ID.
            _ => AuditActor.Anonymous
        };

        return new AuditContext(actor, NormalizeCorrelationId(auditEvent.CorrelationId));
    }

    // Ishodi modula su stringovi ("Allow", "allowed", "NotFound", "denied"...). Normalizacija služi
    // samo za pretragu u fiksnoj tabeli; sve što nije u tabeli je Failure sa unknown_outcome.
    private static (AuditOutcome Outcome, string? ReasonCode) MapOutcome(string? outcome) =>
        KnownOutcomes.TryGetValue(ToSnakeCase(outcome), out var mapped)
            ? mapped
            : (AuditOutcome.Failure, ReasonCodes.UnknownOutcome);

    private static string ToSnakeCase(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length + 4);
        foreach (var character in value.Trim())
        {
            if (char.IsUpper(character) && builder.Length > 0 && builder[^1] != '_')
            {
                builder.Append('_');
            }

            builder.Append(character is '-' or ' ' ? '_' : char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    private static string NormalizeCorrelationId(string? correlationId)
    {
        if (correlationId is not null && ValidCorrelationId().IsMatch(correlationId))
        {
            return correlationId;
        }

        // npr. TraceIdentifier "0HN7…:00000001": nedozvoljeni znakovi postaju '-'.
        var cleaned = new string((correlationId ?? string.Empty)
            .Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-')
            .Take(64)
            .ToArray());

        return cleaned.Length > 0 ? cleaned : Guid.NewGuid().ToString("N");
    }
}
