using NUnit.Framework;
using Platform.Access.Application.Snapshots;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Grants;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Grants;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class ActionScopedElevatedGrantReaderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
    private static readonly string ResultsAction = AccessActions.ResultsSensitiveRead.Id;
    private static readonly string G8Action = AccessActions.AttemptSubmit.Id;

    private readonly Guid adminId = Guid.NewGuid();
    private readonly Guid courseId = Guid.NewGuid();

    private ElevatedGrant Grant(string action) =>
        new(Guid.NewGuid(), adminId, Guid.NewGuid(), action,
            new GrantScope(GrantScopeKind.Course, courseId.ToString("D")),
            "incident review", Now.AddHours(-1), Now.AddHours(1), false);

    private static ActionScopedElevatedGrantReader Scoped(IElevatedGrantReader inner) =>
        new(inner, [ResultsAction]);

    private static FakeGrantReader UnavailableSource() =>
        new((_, _, _) => throw new InvalidOperationException("grant store unavailable"));

    private AccessRequest Request(string action) =>
        AccessRequestBuilder.Default()
            .WithSubject(new SubjectRef(adminId.ToString("D"), AccountState.Active, SystemRole.Administrator))
            .WithAction(action)
            .WithResource(new ResourceRef("attempt", "attempt-9"))
            .Build();

    private EvaluationSnapshotLoader Loader(IElevatedGrantReader grants)
    {
        var resolver = new FakeResourceResolver("attempt", (resource, _) =>
            ValueTask.FromResult<ResourceDescriptor?>(new ResourceDescriptor(
                resource.Type, resource.Id, courseId, Guid.NewGuid(), null,
                new Dictionary<string, AttributeValue>())));
        return EvaluationSnapshotLoader.Create(
            new FakeMembershipReader(), [resolver], grants, new ManualTimeProvider(Now)).Value!;
    }

    [Test]
    public async Task ACC08_GrantReader_ActionWithoutGrantPolicy_NotCalled()
    {
        var source = new FakeGrantReader((_, action, _) =>
            ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>([Grant(action)]));

        var grants = await Scoped(source).GetForHolderAsync(adminId, G8Action, CancellationToken.None);

        Assert.That(grants, Is.Empty);
        Assert.That(source.Calls, Is.Empty);
    }

    [Test]
    public async Task ACC08_GrantReader_GrantPolicyAction_ReadsSource()
    {
        var grant = Grant(ResultsAction);
        var source = new FakeGrantReader((_, _, _) => ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>([grant]));

        var grants = await Scoped(source).GetForHolderAsync(adminId, ResultsAction, CancellationToken.None);

        Assert.That(grants, Is.EqualTo(new[] { grant }));
        Assert.That(source.Calls, Is.EqualTo(new[] { (adminId, ResultsAction) }));
    }

    [Test]
    public async Task ACC08_GrantReader_PassesCallerToken()
    {
        using var cancellation = new CancellationTokenSource();
        CancellationToken received = default;
        var source = new FakeGrantReader((_, _, token) =>
        {
            received = token;
            return ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>([]);
        });

        await Scoped(source).GetForHolderAsync(adminId, ResultsAction, cancellation.Token);

        Assert.That(received, Is.EqualTo(cancellation.Token));
    }

    [Test]
    public void ACC08_GrantReader_SourceFailureForGrantPolicyAction_Propagates()
    {
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await Scoped(UnavailableSource()).GetForHolderAsync(adminId, ResultsAction, CancellationToken.None));
    }

    [Test]
    public async Task ACC08_G8Snapshot_GrantSourceUnavailable_StillLoads()
    {
        var source = UnavailableSource();

        var loaded = await Loader(Scoped(source)).LoadAsync(Request(G8Action), CancellationToken.None);

        Assert.That(loaded.Error, Is.Null);
        Assert.That(loaded.Value!.Grants, Is.Empty);
        Assert.That(source.Calls, Is.Empty);
    }

    [Test]
    public async Task ACC08_ResultsSensitiveRead_GrantSourceUnavailable_Denies()
    {
        var policy = new ResultsSensitiveReadPolicy(Loader(Scoped(UnavailableSource())), new ElevatedGrantValidator());

        var result = await policy.EvaluateOutcomeAsync(Request(ResultsAction), CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(PolicyOutcome.Deny));
        Assert.That(result.Reason, Is.EqualTo(AccessDenialReason.PolicyError));
        Assert.That(result.GrantId, Is.Null);
    }

    [Test]
    public async Task ACC08_ResultsSensitiveRead_GrantSourceAvailable_Permits()
    {
        var grant = Grant(ResultsAction);
        var source = new FakeGrantReader((_, _, _) => ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>([grant]));
        var policy = new ResultsSensitiveReadPolicy(Loader(Scoped(source)), new ElevatedGrantValidator());

        var result = await policy.EvaluateOutcomeAsync(Request(ResultsAction), CancellationToken.None);

        Assert.That(result.Outcome, Is.EqualTo(PolicyOutcome.Permit));
        Assert.That(result.GrantId, Is.EqualTo(grant.Id));
    }
}
