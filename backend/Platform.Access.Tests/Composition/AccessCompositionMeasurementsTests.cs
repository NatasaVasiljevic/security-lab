using System.Diagnostics;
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
        public List<double> ElapsedMilliseconds { get; } = [];

        public ValueTask<CourseMembership?> GetAsync(
            Guid accountId,
            Guid courseId,
            CancellationToken cancellationToken = default)
        {
            var started = Stopwatch.GetTimestamp();
            Calls++;
            Tokens.Add(cancellationToken);
            try
            {
                if (cancellationToken.IsCancellationRequested)
                    return ValueTask.FromCanceled<CourseMembership?>(cancellationToken);
                return ValueTask.FromResult<CourseMembership?>(new CourseMembership(
                    accountId,
                    courseId,
                    CourseRole.Student,
                    MembershipStatus.Active,
                    new HashSet<string>(StringComparer.Ordinal)));
            }
            finally
            {
                ElapsedMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    private sealed class CountingResourceReader : IResourceDescriptorResolver, IResourceOwnershipResolver
    {
        public int CourseCalls { get; private set; }
        public int OwnerCalls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];
        public List<double> CourseElapsedMilliseconds { get; } = [];
        public List<double> OwnerElapsedMilliseconds { get; } = [];

        public ValueTask<Guid?> ResolveCourseIdAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            var started = Stopwatch.GetTimestamp();
            CourseCalls++;
            Tokens.Add(cancellationToken);
            try
            {
                return cancellationToken.IsCancellationRequested
                    ? ValueTask.FromCanceled<Guid?>(cancellationToken)
                    : ValueTask.FromResult<Guid?>(CourseId);
            }
            finally
            {
                CourseElapsedMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        public ValueTask<Guid?> ResolveOwnerIdAsync(
            ResourceRef resource,
            CancellationToken cancellationToken = default)
        {
            var started = Stopwatch.GetTimestamp();
            OwnerCalls++;
            Tokens.Add(cancellationToken);
            try
            {
                return cancellationToken.IsCancellationRequested
                    ? ValueTask.FromCanceled<Guid?>(cancellationToken)
                    : ValueTask.FromResult<Guid?>(AccountId);
            }
            finally
            {
                OwnerElapsedMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    private sealed class CountingAttributeResolver(bool blockUntilCancelled = false) : IResourceAttributeResolver
    {
        public string ResourceType => "attempt";
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];
        public List<double> ElapsedMilliseconds { get; } = [];
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async ValueTask<ResourceDescriptor?> ResolveAsync(
            ResourceRef resource,
            CancellationToken cancellationToken)
        {
            var started = Stopwatch.GetTimestamp();
            Calls++;
            Tokens.Add(cancellationToken);
            try
            {
                if (blockUntilCancelled)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                if (cancellationToken.IsCancellationRequested)
                    return await ValueTask.FromCanceled<ResourceDescriptor?>(cancellationToken);
                return new ResourceDescriptor(
                    resource.Type,
                    resource.Id,
                    CourseId,
                    AccountId,
                    "InProgress",
                    new Dictionary<string, AttributeValue>(StringComparer.Ordinal));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CancellationObserved.TrySetResult();
                return await ValueTask.FromCanceled<ResourceDescriptor?>(cancellationToken);
            }
            finally
            {
                ElapsedMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }
    }

    private sealed class CountingGrantReader : IElevatedGrantReader
    {
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];
        public List<double> ElapsedMilliseconds { get; } = [];

        public ValueTask<IReadOnlyList<ElevatedGrant>> GetForHolderAsync(
            Guid holderId,
            string action,
            CancellationToken cancellationToken)
        {
            var started = Stopwatch.GetTimestamp();
            Calls++;
            Tokens.Add(cancellationToken);
            try
            {
                return cancellationToken.IsCancellationRequested
                    ? ValueTask.FromCanceled<IReadOnlyList<ElevatedGrant>>(cancellationToken)
                    : ValueTask.FromResult<IReadOnlyList<ElevatedGrant>>(Array.Empty<ElevatedGrant>());
            }
            finally
            {
                ElapsedMilliseconds.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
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
        using (var warmup = CreateHarness())
        {
            await warmup.Decision.DecideAsync(Request(), CancellationToken.None);
        }

        using var harness = CreateHarness();
        const int Samples = 50;
        var elapsedMilliseconds = new double[Samples];
        for (var index = 0; index < Samples; index++)
        {
            var started = Stopwatch.StartNew();
            var decision = await harness.Decision.DecideAsync(Request(), CancellationToken.None);
            started.Stop();
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Allow));
            elapsedMilliseconds[index] = started.Elapsed.TotalMilliseconds;
        }

        Array.Sort(elapsedMilliseconds);
        var average = elapsedMilliseconds.Average();
        var p95 = elapsedMilliseconds[(int)Math.Ceiling(Samples * 0.95) - 1];
        TestContext.Progress.WriteLine(
            $"Access composition with deterministic in-memory readers: samples={Samples}, " +
            $"sourceCallsPerDecision=5, meanMs={average:F3}, p95Ms={p95:F3}; " +
            $"membership={Describe(harness.Memberships.ElapsedMilliseconds)}, " +
            $"course={Describe(harness.Resources.CourseElapsedMilliseconds)}, " +
            $"owner={Describe(harness.Resources.OwnerElapsedMilliseconds)}, " +
            $"attributes={Describe(harness.Attributes.ElapsedMilliseconds)}, " +
            $"grants={Describe(harness.Grants.ElapsedMilliseconds)}.");

        Assert.Multiple(() =>
        {
            Assert.That(harness.Memberships.Calls, Is.EqualTo(2 * Samples));
            Assert.That(harness.Resources.CourseCalls, Is.EqualTo(Samples));
            Assert.That(harness.Resources.OwnerCalls, Is.EqualTo(Samples));
            Assert.That(harness.Attributes.Calls, Is.EqualTo(Samples));
            Assert.That(harness.Grants.Calls, Is.Zero);
            Assert.That(harness.Memberships.ElapsedMilliseconds, Has.Count.EqualTo(2 * Samples));
            Assert.That(harness.Resources.CourseElapsedMilliseconds, Has.Count.EqualTo(Samples));
            Assert.That(harness.Resources.OwnerElapsedMilliseconds, Has.Count.EqualTo(Samples));
            Assert.That(harness.Attributes.ElapsedMilliseconds, Has.Count.EqualTo(Samples));
            Assert.That(harness.Grants.ElapsedMilliseconds, Is.Empty);
            Assert.That(harness.Memberships.ElapsedMilliseconds, Has.All.GreaterThanOrEqualTo(0));
            Assert.That(harness.Resources.CourseElapsedMilliseconds, Has.All.GreaterThanOrEqualTo(0));
            Assert.That(harness.Resources.OwnerElapsedMilliseconds, Has.All.GreaterThanOrEqualTo(0));
            Assert.That(harness.Attributes.ElapsedMilliseconds, Has.All.GreaterThanOrEqualTo(0));
            Assert.That(harness.Grants.ElapsedMilliseconds, Has.All.GreaterThanOrEqualTo(0));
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
        var started = Stopwatch.StartNew();

        var decision = await harness.Decision.DecideAsync(Request(), cancellation.Token);
        await harness.Attributes.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(1));
        started.Stop();
        TestContext.Progress.WriteLine(
            $"Access cancellation reached the attribute reader after {started.Elapsed.TotalMilliseconds:F3} ms.");
        TestContext.Progress.WriteLine(
            $"Cancelled attribute source duration: {Describe(harness.Attributes.ElapsedMilliseconds)}.");

        Assert.Multiple(() =>
        {
            Assert.That(decision.Outcome, Is.EqualTo(AccessOutcome.Deny));
            Assert.That(decision.DenialReason, Is.EqualTo(AccessDenialReason.PolicyError));
            Assert.That(harness.Attributes.Tokens.Single().CanBeCanceled, Is.True);
        });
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

    private static string Describe(IEnumerable<double> elapsedMilliseconds)
    {
        var samples = elapsedMilliseconds.OrderBy(value => value).ToArray();
        if (samples.Length == 0)
        {
            return "calls=0";
        }

        var p95Index = (int)Math.Ceiling(samples.Length * 0.95) - 1;
        return $"calls={samples.Length},meanMs={samples.Average():F3},p95Ms={samples[p95Index]:F3}";
    }
}
