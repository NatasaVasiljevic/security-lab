using NUnit.Framework;
using Platform.Audit.Contracts;
using Platform.Audit.Domain;

namespace Platform.Audit.Tests;

internal static class AuditEventExamples
{
    /// <summary>Builds a record from valid input; the test fails if the input is refused.</summary>
    public static AuditEvent ValidEvent(
        Guid id,
        DateTimeOffset occurredAt,
        AuditEventDraft draft,
        AuditContext context)
    {
        var result = AuditEvent.Create(id, occurredAt, draft, context);

        Assert.That(result, Is.InstanceOf<AuditEventResult.Success>());
        return ((AuditEventResult.Success)result).Event;
    }
}
