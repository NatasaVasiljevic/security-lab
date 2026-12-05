using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Grants;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class GrantReaderCompositionTests
{
    private static readonly Guid HolderId = Guid.NewGuid();

    private static async Task<FakeGrantReader> LoadSnapshotFor(string action)
    {
        var grants = new FakeGrantReader();
        var services = new ServiceCollection();
        services.AddSingleton<IElevatedGrantReader>(grants);
        services.AddDefaultContextualRules();
        services.AddAccessControl();
        using var provider = services.BuildServiceProvider();

        var loaded = await provider.GetRequiredService<IEvaluationSnapshotLoader>().LoadAsync(
            new AccessRequest(
                new SubjectRef(HolderId.ToString("D"), AccountState.Active, SystemRole.Administrator),
                action,
                new ResourceRef("attempt", "attempt-9"),
                "acc08-grant-composition"),
            CancellationToken.None);

        Assert.That(loaded.Error, Is.Null);
        return grants;
    }

    [Test]
    public async Task ACC08_AccessControlComposition_ResultsSensitiveRead_ReadsGrantSource()
    {
        var grants = await LoadSnapshotFor(AccessActions.ResultsSensitiveRead.Id);

        Assert.That(grants.Calls, Is.EqualTo(new[] { (HolderId, AccessActions.ResultsSensitiveRead.Id) }));
    }

    [Test]
    public async Task ACC08_AccessControlComposition_G8Action_DoesNotReadGrantSource()
    {
        var grants = await LoadSnapshotFor(AccessActions.AttemptCreate.Id);

        Assert.That(grants.Calls, Is.Empty);
    }
}
