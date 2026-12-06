using Platform.LabLocalization.Application;

namespace Platform.LabLocalization.Tests.Fakes;

using LabLocalization = Platform.LabLocalization.Domain.LabLocalization;

/// <summary>Remembers every recorded translation, so a test can check what reached the audit log.</summary>
public sealed class FakeLocalizationAudit : ILocalizationAudit
{
    public List<(Guid LabId, LabLocalization Translation)> Recorded { get; } = [];

    public Task TranslationAddedAsync(Guid labId, LabLocalization translation)
    {
        Recorded.Add((labId, translation));
        return Task.CompletedTask;
    }
}
