using Platform.Api.Modules.Laboratories.Application;

namespace Laboratories.Tests;

// LAB-03 (KT2): audit odbijanja za testove servisa; samo pamti pozive.
public sealed class TestLabAccessAudit : ILabAccessAudit
{
    public List<(string Action, Guid CourseId, string ReasonCode)> Denied { get; } = new();

    public Task RecordDeniedAsync(string action, Guid courseId, string reasonCode)
    {
        Denied.Add((action, courseId, reasonCode));
        return Task.CompletedTask;
    }
}
