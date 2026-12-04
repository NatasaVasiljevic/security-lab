using NUnit.Framework;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Auditing;

namespace Platform.Tests.LabVisibility;

// #323: ToDraft vraća rezultat. Testovima koji proveravaju sam zapis treba uspešan draft.
internal static class LabVisibilityAuditDrafts
{
    public static AuditEventDraft Of(LabVisibilityAuditEvent auditEvent, Guid? courseId = null)
    {
        var result = LabVisibilityAuditMapping.ToDraft(auditEvent, courseId);
        if (result is LabVisibilityResult<AuditEventDraft>.Success success)
            return success.Value;

        Assert.Fail($"Expected an audit draft, got {result}.");
        return null!;
    }
}
