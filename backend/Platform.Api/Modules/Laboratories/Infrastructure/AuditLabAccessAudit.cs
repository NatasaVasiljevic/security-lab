using System.Text;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Audit.Contracts;

namespace Platform.Api.Modules.Laboratories.Infrastructure;

// LAB-03 (KT2): odbijen pristup laboratoriji kao access.denied dogadjaj u AUD-01.
// Akter, vreme i correlation ID postavlja Audit iz serverskog konteksta; mi saljemo samo
// radnju, kurs i kod razloga (bez naslova, sadrzaja i licnih podataka).
// Result pattern: neuspeh je AuditWriteResult (Rejected / Unavailable), a ne izuzetak.
// Sve osim Recorded je tehnicki alarm u log bez sadrzaja; odbijanje ostaje isto.
public sealed class AuditLabAccessAudit(
    IAuditWriter writer,
    ILogger<AuditLabAccessAudit> logger) : ILabAccessAudit
{
    public const string PolicyIdPrefix = "lab03.";
    public const string PolicyVersion = "v1";

    public async Task RecordDeniedAsync(string action, Guid courseId, string reasonCode)
    {
        AuditEventDraft draft = ToDraft(action, courseId, reasonCode);

        // Odluka je vec doneta: po ugovoru Audit-a (CONTRACTS.md, obaveza 3) saljemo CancellationToken.None,
        // pa otkazan HTTP zahtev ne gubi zapis, a writer ne prekida upis otkazivanjem.
        AuditWriteResult result = await writer.WriteAsync(draft, CancellationToken.None);

        if (!result.IsRecorded)
        {
            logger.LogWarning(
                "Laboratory access audit not recorded: action={Action} status={Status} rejection={Rejection}",
                action, result.Status, result.RejectionCode);
        }
    }

    // access.denied: action, denialReason, policyId = lab03.<kod>, policyVersion; kurs ako postoji.
    public static AuditEventDraft ToDraft(string action, Guid courseId, string reasonCode) =>
        new(
            AuditEventTypes.AccessDenied,
            AuditOutcome.Denied,
            CourseId: courseId == Guid.Empty ? null : courseId,
            Details: new Dictionary<string, string>
            {
                ["action"] = action,
                ["denialReason"] = "policy_denied",
                ["policyId"] = PolicyIdPrefix + ToAuditCode(reasonCode),
                ["policyVersion"] = PolicyVersion,
            });

    // NotCourseMember -> not_course_member (format koji Audit prihvata).
    public static string ToAuditCode(string reasonCode)
    {
        var builder = new StringBuilder();
        foreach (char c in reasonCode)
        {
            if (char.IsUpper(c) && builder.Length > 0)
            {
                builder.Append('_');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
