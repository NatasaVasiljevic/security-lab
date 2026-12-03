using Platform.Api.Modules.Laboratories.Application;

namespace Laboratories.Tests;

internal sealed class TestLaboratoryMutationAudit : ILaboratoryMutationAudit
{
    public List<LaboratoryMutation> Events { get; } = [];
    public Task RecordAsync(LaboratoryMutation mutation)
    {
        Events.Add(mutation);
        return Task.CompletedTask;
    }
}
