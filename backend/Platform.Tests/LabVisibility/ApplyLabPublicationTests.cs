using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Composition;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Application.Publication;
using Platform.LabVisibility.Composition;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.LabVisibility.Infrastructure.Auditing;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabVisibility.Infrastructure.Publication;
using Platform.TestSupport;

namespace Platform.Tests.LabVisibility;

// AUT-07 (KT2, kartica AUT-07-2): pravila objave i arhiviranja nad ILabPublicationSource.
public sealed class ApplyLabPublicationTests
{
    private const string Secret = "TAJNI-ODGOVOR-PUB-91c2";
    private const string TeacherId = "11111111-1111-1111-1111-111111111111";

    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private ServiceProvider provider = null!;
    private RecordingAudit audit = null!;
    private Guid labId;

    [SetUp]
    public void SetUp()
    {
        audit = new RecordingAudit();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLabVisibility();
        services.AddLabVisibilityAccess();
        services.AddAccessControl();
        services.RemoveAll<ILabVisibilityAudit>();
        services.AddSingleton<ILabVisibilityAudit>(audit);

        provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        labId = Guid.NewGuid();
    }

    [TearDown]
    public async Task TearDown() => await provider.DisposeAsync();

    [Test]
    public async Task DraftWithCompleteKey_PublishedBySource_BecomesPublished_AndIsAudited()
    {
        var content = SaveContent(LabVisibilityState.Draft, "t1", "t2");
        await SaveKeyAsync(content);
        SetSource(LabPublicationStatus.Published);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Published));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Published));
        Assert.That(audit.Events, Has.Count.EqualTo(1));
        Assert.That(audit.Events[0].Action, Is.EqualTo(LabPublicationAuditActions.Publish));
        Assert.That(audit.Events[0].Outcome, Is.EqualTo(ApplyLabPublication.Succeeded));
        Assert.That(audit.Events[0].ActorId, Is.EqualTo(TeacherId));
    }

    // Negativni test: objava bez ključa se odbija, laboratorija ostaje nacrt, a pokušaj je u auditu.
    [Test]
    public async Task DraftWithoutKey_IsRejected_StaysDraft_AndIsAudited()
    {
        SaveContent(LabVisibilityState.Draft, "t1");
        SetSource(LabPublicationStatus.Published);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Rejected));
        Assert.That(result.ReasonCode, Is.EqualTo(ApplyLabPublication.KeyIncomplete));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Draft));
        Assert.That(audit.Events, Has.Count.EqualTo(1));
        Assert.That(audit.Events[0].Action, Is.EqualTo(LabPublicationAuditActions.Publish));
        Assert.That(audit.Events[0].Outcome, Is.EqualTo(ApplyLabPublication.KeyIncomplete));
    }

    // Negativni test: ključ je upisan, pa je posle dodat zadatak bez odgovora → ključ više nije potpun.
    [Test]
    public async Task DraftWhoseKeyMissesNewTask_IsRejected()
    {
        var oldContent = SaveContent(LabVisibilityState.Draft, "t1");
        await SaveKeyAsync(oldContent);
        SaveContent(LabVisibilityState.Draft, "t1", "t2");
        SetSource(LabPublicationStatus.Published);

        var result = await ApplyAsync();

        Assert.That(result.ReasonCode, Is.EqualTo(ApplyLabPublication.KeyIncomplete));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Draft));
    }

    [Test]
    public async Task Published_ArchivedBySource_BecomesArchived_AndIsAudited()
    {
        SaveContent(LabVisibilityState.Published, "t1");
        SetSource(LabPublicationStatus.Archived);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Archived));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Archived));
        Assert.That(audit.Events.Single().Action, Is.EqualTo(LabPublicationAuditActions.Archive));
        Assert.That(audit.Events.Single().Outcome, Is.EqualTo(ApplyLabPublication.Succeeded));
    }

    // Negativni test: iz arhive nema povratka; nacrt ne može direktno u arhivu.
    [TestCase(LabVisibilityState.Archived, LabPublicationStatus.Published)]
    [TestCase(LabVisibilityState.Published, LabPublicationStatus.Draft)]
    [TestCase(LabVisibilityState.Draft, LabPublicationStatus.Archived)]
    public async Task InvalidTransition_IsRejected_AndStateIsKept(
        LabVisibilityState current,
        LabPublicationStatus reported)
    {
        var content = SaveContent(current, "t1");
        await SaveKeyAsync(content);
        SetSource(reported);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Rejected));
        Assert.That(result.ReasonCode, Is.EqualTo(ApplyLabPublication.InvalidTransition));
        Assert.That(await StateAsync(), Is.EqualTo(current));
        Assert.That(audit.Events.Single().Outcome, Is.EqualTo(ApplyLabPublication.InvalidTransition));
    }

    // Negativni test (stub ugovora): nepoznata laboratorija kod vlasnika objave → ništa se ne menja.
    [Test]
    public async Task LabUnknownToPublicationSource_NothingChanges()
    {
        SaveContent(LabVisibilityState.Draft, "t1");

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.NotFound));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Draft));
        Assert.That(audit.Events, Is.Empty);
    }

    [Test]
    public async Task SameState_IsUnchanged_AndNotAudited()
    {
        SaveContent(LabVisibilityState.Published, "t1");
        SetSource(LabPublicationStatus.Published);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Unchanged));
        Assert.That(audit.Events, Is.Empty);
    }

    [Test]
    public void PublicationAuditActions_AreKnownLabVisibilityActions()
    {
        // Trajni audit upisuje samo radnje iz LabVisibilityActions.Audited; ostale odbacuje uz alarm.
        Assert.That(LabVisibilityActions.Audited, Does.Contain(LabPublicationAuditActions.Publish));
        Assert.That(LabVisibilityActions.Audited, Does.Contain(LabPublicationAuditActions.Archive));

        // Nisu radnje pristupa tima 3.
        Assert.That(LabVisibilityActions.All, Does.Not.Contain(LabPublicationAuditActions.Publish));
        Assert.That(LabVisibilityActions.All, Does.Not.Contain(LabPublicationAuditActions.Archive));
    }

    // Događaji objave prolaze kroz trajni audit (#226) sa pravim ishodom i kodom razloga,
    // a ne kao unknown_outcome, i odgovaraju AUD katalogu.
    [TestCase(LabPublicationAuditActions.Publish, ApplyLabPublication.Succeeded, AuditOutcome.Success, null)]
    [TestCase(LabPublicationAuditActions.Archive, ApplyLabPublication.Succeeded, AuditOutcome.Success, null)]
    [TestCase(LabPublicationAuditActions.Publish, ApplyLabPublication.KeyIncomplete, AuditOutcome.Denied, "key_incomplete")]
    [TestCase(LabPublicationAuditActions.Publish, ApplyLabPublication.InvalidTransition, AuditOutcome.Denied, "invalid_transition")]
    [TestCase(LabPublicationAuditActions.Archive, ApplyLabPublication.StateChanged, AuditOutcome.Denied, "state_changed")]
    public void PublicationAuditEvent_MapsToDurableAuditCatalog(
        string action,
        string outcome,
        AuditOutcome expectedOutcome,
        string? expectedReason)
    {
        var auditEvent = new LabVisibilityAuditEvent(
            action, Guid.NewGuid(), Guid.NewGuid().ToString(), outcome, "corr-1");

        var draft = LabVisibilityAuditMapping.ToDraft(auditEvent);
        var context = LabVisibilityAuditMapping.ToContext(auditEvent);

        Assert.That(AuditEventCatalog.TryGet(draft.EventType, out var schema), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(draft.Outcome, Is.EqualTo(expectedOutcome));
            Assert.That(draft.Details!["action"], Is.EqualTo(action));
            Assert.That(
                draft.Details.TryGetValue("reasonCode", out var reason) ? reason : null,
                Is.EqualTo(expectedReason));
            Assert.That(schema!.ActorsByOutcome[draft.Outcome], Does.Contain(context.Actor.Kind));
            Assert.That(draft.Details.Keys, Is.SubsetOf(schema.Details.Keys));
        });
    }

    // Objava bez korisnika (sinhronizacija sa REV-om) se upisuje kao servisni akter, ne kao Anonymous,
    // pa je AUD katalog prihvata i za uspeh (Success) i za odbijanje (Denied).
    [TestCase(true, AuditOutcome.Success)]
    [TestCase(false, AuditOutcome.Denied)]
    public async Task WithoutUser_IsAuditedAsPublicationSyncService(bool completeKey, AuditOutcome expectedOutcome)
    {
        var content = SaveContent(LabVisibilityState.Draft, "t1");
        if (completeKey)
            await SaveKeyAsync(content);
        SetSource(LabPublicationStatus.Published);

        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ApplyLabPublication>()
                .ExecuteAsync(labId, null, Guid.NewGuid().ToString("N"));
        }

        var auditEvent = audit.Events.Single();
        var draft = LabVisibilityAuditMapping.ToDraft(auditEvent);
        var context = LabVisibilityAuditMapping.ToContext(auditEvent);

        Assert.That(AuditEventCatalog.TryGet(draft.EventType, out var schema), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(auditEvent.ActorId, Is.EqualTo(PublicationSyncPrincipal.Id));
            Assert.That(context.Actor, Is.EqualTo(AuditActor.ForService(PublicationSyncPrincipal.ServiceActorId)));
            Assert.That(draft.Outcome, Is.EqualTo(expectedOutcome));
            Assert.That(schema!.ActorsByOutcome[draft.Outcome], Does.Contain(AuditActorKind.Service));
        });
    }

    // #323 (AUT-07-4): status koji ugovor ne poznaje je rezultat, ne izuzetak; laboratorija ostaje kakva jeste.
    [Test]
    public async Task UnknownPublicationStatus_IsRejected_WithoutException_AndNothingChanges()
    {
        SaveContent(LabVisibilityState.Draft, "t1");
        SetSource((LabPublicationStatus)99);

        var result = await ApplyAsync();

        Assert.That(result.Outcome, Is.EqualTo(LabPublicationOutcome.Rejected));
        Assert.That(result.ReasonCode, Is.EqualTo(LabVisibilityErrorCodes.UnknownPublicationStatus));
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Draft));
        Assert.That(audit.Events, Is.Empty);
    }

    // #323 (AUT-07-4): stub ne baca izuzetak ni za null; odbija ga rezultatom i zadržava postojeće stanje.
    [Test]
    public async Task PublicationStub_SetNull_IsRejectedWithoutException()
    {
        var stub = provider.GetRequiredService<StubLabPublicationSource>();
        var before = await stub.GetAsync(LabVisibilityDemoSeed.PublishedLabId);

        Assert.That(stub.Set(null), Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.MissingLabId)));
        Assert.That(
            stub.Set(new LabPublication(Guid.Empty, Guid.NewGuid(), LabPublicationStatus.Published, DateTimeOffset.UtcNow)),
            Is.EqualTo(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.MissingLabId)));
        Assert.That(await stub.GetAsync(LabVisibilityDemoSeed.PublishedLabId), Is.EqualTo(before));
    }

    // Uslovna promena (T27): ako stanje nije ono koje je objava očekivala, ništa se ne prepisuje.
    [Test]
    public async Task StateStore_ChangesOnlyFromExpectedState()
    {
        SaveContent(LabVisibilityState.Published, "t1");
        var states = provider.GetRequiredService<ILabPublicationStateStore>();

        var changed = await states.TryChangeStateAsync(labId, LabVisibilityState.Draft, LabVisibilityState.Archived);

        Assert.That(changed, Is.False);
        Assert.That(await StateAsync(), Is.EqualTo(LabVisibilityState.Published));
    }

    // AUD-03: ni rezultat ni audit objave ne nose odgovor iz ključa.
    [Test]
    public async Task PublicationResultAndAudit_NeverContainAnswer()
    {
        var content = SaveContent(LabVisibilityState.Draft, "t1", "t2");
        await SaveKeyAsync(content);
        SetSource(LabPublicationStatus.Published);

        var result = await ApplyAsync();

        Assert.That(result.ToString(), Does.Not.Contain(Secret));
        Assert.That(string.Join("|", audit.Events), Does.Not.Contain(Secret));
    }

    private LabPublicContent SaveContent(LabVisibilityState state, params string[] taskIds)
    {
        var content = TestLabs.NewLab(
            labId,
            CourseId,
            Guid.Parse(TeacherId),
            state,
            "Objava: analiza dnevnika",
            "Pronađi povezane događaje",
            taskIds.Select((id, index) => TestLabs.NewTask(id, index + 1, $"Pitanje {id}?", ["A", "B"])).ToArray());

        provider.GetRequiredService<InMemoryLabPublicContentReader>().Save(content);
        return content;
    }

    private ValueTask<LabVisibilityResult> SaveKeyAsync(LabPublicContent content) =>
        provider.GetRequiredService<IEvaluatorKeyStore>().SaveAsync(
            TestLabs.NewKey(content, content.Tasks.Select(task => TestLabs.NewAnswer(task.TaskId, Secret)).ToArray()));

    private void SetSource(LabPublicationStatus status) =>
        provider.GetRequiredService<StubLabPublicationSource>()
            .Set(new LabPublication(labId, Guid.NewGuid(), status, DateTimeOffset.UtcNow));

    private async Task<LabPublicationResult> ApplyAsync()
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<ApplyLabPublication>()
            .ExecuteAsync(labId, TeacherId, Guid.NewGuid().ToString("N"));
    }

    private async Task<LabVisibilityState?> StateAsync() =>
        (await provider.GetRequiredService<ILabPublicContentReader>().GetAsync(labId))?.State;

    private sealed class RecordingAudit : ILabVisibilityAudit
    {
        public List<LabVisibilityAuditEvent> Events { get; } = [];

        public ValueTask WriteAsync(LabVisibilityAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return ValueTask.CompletedTask;
        }
    }
}
