using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Application.Snapshots;
using Platform.Access.Composition;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Infrastructure.Grants;
using Platform.Access.Infrastructure.Membership;
using Microsoft.Extensions.DependencyInjection;

namespace Platform.Access.Tests.Composition;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class AccessCompositionMeasurementsTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly ResourceRef Attempt = new("attempt", "attempt-measurement");

    private sealed class CountingMembershipReader : IMembershipReader
    {
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            Tokens.Add(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<CourseMembership?>(new CourseMembership(
                accountId,
                courseId,
                CourseRole.Student,
                MembershipStatus.Active,
                new HashSet<string>(StringComparer.Ordinal)));
        }
    }

    private sealed class CountingResourceReader : IResourceDescriptorResolver, IResourceOwnershipResolver
    {
        public int CourseCalls { get; private set; }
        public int OwnerCalls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];

        public ValueTask<Guid?> ResolveCourseIdAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            CourseCalls++;
            Tokens.Add(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<Guid?>(CourseId);
        }

        public ValueTask<Guid?> ResolveOwnerIdAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            OwnerCalls++;
            Tokens.Add(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<Guid?>(AccountId);
        }
    }

    private sealed class CountingAttributeResolver(bool blockUntilCancelled = false) : IResourceAttributeResolver
    {
        public string ResourceType => "attempt";
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<ResourceDescriptor?> ResolveAsync(
            ResourceRef resource,
            CancellationToken cancellationToken)
        {
            Calls++;
            Tokens.Add(cancellationToken);
            if (blockUntilCancelled)
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    CancellationObserved.TrySetResult();
                    throw;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new ResourceDescriptor(
                resource.Type,
                resource.Id,
                CourseId,
                AccountId,
                "InProgress",
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal));
        }
    }

    private sealed class CountingGrantReader : IElevatedGrantReader
    {
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];

        public ValueTask<IReadOnlyList<ElevatedGrant>> GetForHolderAsync(
            Guid holderId,
            string action,
            CancellationToken cancellationToken)
        {
            Calls++;
            Tokens.Add(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>(Array.Empty<ElevatedGrant>());
        }
    }

    private sealed record Harness(
        ServiceProvider Provider,
        CountingMembershipReader Memberships,
        CountingResourceReader Resources,
        CountingAttributeResolver Attributes,
        CountingGrantReader Grants) : IDisposable
    {
        public IAccessDecision Decision => Provider.GetRequiredService<IAccessDecision>();

        public void Dispose() => Provider.Dispose();
    }

    [Test]
    public async Task ACC08_AccessCompositionMeasurements_RecordSourceCallsAndCancellableTokens()
    {
        using var harness = CreateHarness();
        var decision = await harness.Decision.DecideAsync(Request(), CancellationToken.None);

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
        Assert.Multiple(() =>
        {
            Assert.That(harness.Memberships.Calls, Is.EqualTo(2));
            Assert.That(harness.Resources.CourseCalls, Is.EqualTo(1));
            Assert.That(harness.Resources.OwnerCalls, Is.EqualTo(1));
            Assert.That(harness.Attributes.Calls, Is.EqualTo(1));
            Assert.That(harness.Grants.Calls, Is.EqualTo(1));
            Assert.That(harness.Memberships.Tokens.All(token => token.CanBeCanceled), Is.True);
            Assert.That(harness.Resources.Tokens.All(token => token.CanBeCanceled), Is.True);
            Assert.That(harness.Attributes.Tokens.All(token => token.CanBeCanceled), Is.True);
            Assert.That(harness.Grants.Tokens.All(token => token.CanBeCanceled), Is.True);
        });
    }

    [Test]
    public async Task ACC08_AccessCompositionCancellationReachesAttributeSource()
    {
        using var harness = CreateHarness(blockAttributes: true);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var decision = await harness.Decision.DecideAsync(Request(), cancellation.Token);
        await harness.Attributes.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));

        Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
        Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
        Assert.That(harness.Attributes.Tokens.Single().CanBeCanceled, Is.True);
    }

    private static Harness CreateHarness(bool blockAttributes = false)
    {
        var memberships = new CountingMembershipReader();
        var resources = new CountingResourceReader();
        var attributes = new CountingAttributeResolver(blockAttributes);
        var grants = new CountingGrantReader();
        var services = new ServiceCollection();
        services.AddSingleton<IMembershipReader>(memberships);
        services.AddSingleton<IResourceDescriptorResolver>(resources);
        services.AddSingleton<IResourceOwnershipResolver>(resources);
        services.AddSingleton<IResourceAttributeResolver>(attributes);
        services.AddSingleton<IElevatedGrantReader>(grants);
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        services.AddDefaultContextualRules();
        services.AddAccessControl();

        return new Harness(services.BuildServiceProvider(), memberships, resources, attributes, grants);
    }

    private static AccessRequest Request() =>
        new(
            new SubjectRef(AccountId.ToString("D"), AccountState.Active),
            AccessActions.AttemptSubmit.Id,
            Attempt,
            "access-measurement");
}
