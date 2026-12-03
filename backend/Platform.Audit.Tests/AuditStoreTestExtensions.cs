using NUnit.Framework;
using Platform.Audit.Application;
using Platform.Audit.Domain;

namespace Platform.Audit.Tests;

internal static class AuditStoreTestExtensions
{
    public static async Task<AuditEvent?> FindEventAsync(this IAuditEventStore store, Guid id)
    {
        var result = await store.FindAsync(id);
        Assert.That(result, Is.Not.InstanceOf<AuditEventReadResult.Unavailable>());
        return (result as AuditEventReadResult.Found)?.Event;
    }

    public static AuditEvent StoredEvent(this AuditEventResult result)
    {
        Assert.That(result, Is.InstanceOf<AuditEventResult.Success>());
        return ((AuditEventResult.Success)result).Event;
    }
}
