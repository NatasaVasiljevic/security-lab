using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Audit.Contracts;
using Platform.Membership.Application;
using Platform.Membership.Composition;
using Platform.Membership.Domain;
using Platform.Membership.Infrastructure.Delegations;
using Platform.Membership.Tests.Testing;

namespace Platform.Membership.Tests.Delegations;

// ACC-07-8: zapis u audit kada delegacija sama istekne.
[TestFixture]
public sealed class DelegationExpiryRecorderTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid Assistant = Guid.NewGuid();
    private static readonly Guid Teacher = Guid.NewGuid();
    private static readonly DateTimeOffset GrantedAt = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ExpiresAt = GrantedAt.AddDays(2);
    private static readonly DateTimeOffset Now = ExpiresAt.AddMinutes(3);

    private InMemoryDelegationStore store = null!;

    [SetUp]
    public void SetUp() => store = new InMemoryDelegationStore();

    [Test]
    public async Task Expired_delegation_is_recorded_once_with_the_service_actor()
    {
        var delegation = Seed(ExpiresAt);

        var recorded = await Recorder().RecordExpiredAsync(CancellationToken.None);

        Assert.That(recorded, Is.EqualTo(1));
        Assert.That(store.Audits, Has.Count.EqualTo(1));
        var (eventType, audited, context) = store.Audits[0];
        Assert.That(eventType, Is.EqualTo(AuditEventTypes.CourseDelegationExpired));
        Assert.That(audited.Id, Is.EqualTo(delegation.Id));
        Assert.That(context.Actor, Is.EqualTo(AuditActor.ForService(DelegationAuditEvents.ExpiryServiceId)));
        Assert.That(delegation.ExpiryRecordedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task Second_round_does_not_record_the_same_expiry_again()
    {
        Seed(ExpiresAt);
        var recorder = Recorder();

        var first = await recorder.RecordExpiredAsync(CancellationToken.None);
        var second = await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(first, Is.EqualTo(1));
        Assert.That(second, Is.Zero);
        Assert.That(store.Audits, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Active_and_revoked_delegations_are_not_recorded_as_expired()
    {
        var active = Seed(Now.AddDays(1));
        var revoked = Seed(ExpiresAt);
        revoked.Revoke(Teacher, GrantedAt.AddHours(1));

        var recorded = await Recorder().RecordExpiredAsync(CancellationToken.None);

        Assert.That(recorded, Is.Zero);
        Assert.That(store.Audits, Is.Empty);
        Assert.That(active.ExpiryRecordedAt, Is.Null);
        Assert.That(revoked.ExpiryRecordedAt, Is.Null);
    }

    [Test]
    public async Task One_round_records_at_most_100_delegations_and_the_rest_in_the_next_round()
    {
        for (var i = 0; i < 150; i++)
        {
            Seed(ExpiresAt.AddSeconds(-i));
        }

        var recorder = Recorder();

        var first = await recorder.RecordExpiredAsync(CancellationToken.None);
        var second = await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(DelegationExpiryRecorder.BatchSize, Is.EqualTo(100));
        Assert.That(first, Is.EqualTo(100));
        Assert.That(second, Is.EqualTo(50));
        Assert.That(store.All.All(d => d.ExpiryRecordedAt is not null), Is.True);
        Assert.That(store.Audits.Select(a => a.Delegation.Id).Distinct().Count(), Is.EqualTo(150));
    }

    [Test]
    public async Task When_audit_is_unavailable_nothing_is_marked_and_the_next_round_retries()
    {
        var delegation = Seed(ExpiresAt);
        var recorder = Recorder();

        store.SimulateAuditFailure = true;
        var whileDown = await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(whileDown, Is.Zero);
        Assert.That(delegation.ExpiryRecordedAt, Is.Null);

        store.SimulateAuditFailure = false;
        var afterRecovery = await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(afterRecovery, Is.EqualTo(1));
        Assert.That(store.Audits, Has.Count.EqualTo(1));
    }

    // #323: nedostupna baza nije izuzetak koji gasi posao, nego upozorenje i novi pokušaj u sledećem krugu.
    [Test]
    public async Task Unavailable_database_records_nothing_and_the_next_round_retries()
    {
        var delegation = Seed(ExpiresAt);
        var log = new RecordingLogger<DelegationExpiryRecorder>();
        var recorder = new DelegationExpiryRecorder(store, new FixedTimeProvider(Now), log);

        store.SimulateUnavailable = true;
        var whileDown = await recorder.RecordExpiredAsync(CancellationToken.None);
        store.SimulateUnavailable = false;
        var afterRecovery = await recorder.RecordExpiredAsync(CancellationToken.None);

        Assert.That(whileDown, Is.Zero);
        Assert.That(log.Entries[0].Level, Is.EqualTo(LogLevel.Warning));
        Assert.That(afterRecovery, Is.EqualTo(1));
        Assert.That(delegation.ExpiryRecordedAt, Is.EqualTo(Now));
    }

    [Test]
    public async Task Cancelled_round_stops_without_an_exception()
    {
        Seed(ExpiresAt);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var recorded = await Recorder().RecordExpiredAsync(cancelled.Token);

        Assert.That(recorded, Is.Zero);
        Assert.That(store.Audits, Is.Empty);
    }

    // Bez ConnectionStrings:Membership (kao većina API test hostova) posao se ne pokreće: ne dira bazu,
    // ne baca izuzetak koji bi ugasio aplikaciju, a u log-u ostaje upozorenje (#323, bez try/catch).
    [Test]
    public async Task Without_a_membership_connection_string_the_service_does_not_run()
    {
        Seed(ExpiresAt);
        var log = new RecordingLogger<DelegationExpiryRecorder>();
        var recorder = new DelegationExpiryRecorder(
            store, new FixedTimeProvider(Now), log, new ConfigurationBuilder().Build());

        await recorder.StartAsync(CancellationToken.None);
        var execution = recorder.ExecuteTask!;
        await Task.WhenAny(execution, Task.Delay(TimeSpan.FromSeconds(5)));
        var finishedOnItsOwn = execution.IsCompletedSuccessfully;
        await recorder.StopAsync(CancellationToken.None);

        Assert.That(finishedOnItsOwn, Is.True);
        Assert.That(store.Audits, Is.Empty);
        Assert.That(log.Entries.Single().Level, Is.EqualTo(LogLevel.Warning));
    }

    [Test]
    public async Task Correlation_id_matches_the_audit_contract()
    {
        Seed(ExpiresAt);

        await Recorder().RecordExpiredAsync(CancellationToken.None);

        Assert.That(
            store.Audits[0].Context.CorrelationId,
            Does.Match(new Regex(@"^[A-Za-z0-9._-]{1,64}\z")));
    }

    [Test]
    public async Task Running_service_records_expiry_on_start_and_stops_cleanly()
    {
        Seed(ExpiresAt);
        var recorder = Recorder();

        await recorder.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (store.Audits.Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await recorder.StopAsync(CancellationToken.None);

        Assert.That(store.Audits, Has.Count.EqualTo(1));
        Assert.That(recorder.ExecuteTask!.IsCompletedSuccessfully, Is.True);
    }

    [Test]
    public void Runs_every_five_minutes()
    {
        Assert.That(DelegationExpiryRecorder.Interval, Is.EqualTo(TimeSpan.FromMinutes(5)));
    }

    [Test]
    public void Module_registers_the_recorder_as_a_hosted_service()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());

        services.AddMembershipModule(new TestHostEnvironment("Development"));

        Assert.That(
            services.Any(d => d.ServiceType == typeof(IHostedService)
                              && d.ImplementationType == typeof(DelegationExpiryRecorder)),
            Is.True);
    }

    private DelegationExpiryRecorder Recorder() =>
        new(store, new FixedTimeProvider(Now), NullLogger<DelegationExpiryRecorder>.Instance);

    private CourseDelegation Seed(DateTimeOffset expiresAt)
    {
        var delegation = CourseDelegation.Grant(Course, Assistant, "lab.read", Teacher, GrantedAt, expiresAt);
        store.Seed(delegation);
        return delegation;
    }
}
