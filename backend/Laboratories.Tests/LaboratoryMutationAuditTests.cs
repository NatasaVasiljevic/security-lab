using Microsoft.Extensions.Logging.Abstractions;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;
using Platform.Audit.Contracts;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Infrastructure.Membership;
using Platform.LabVisibility.Infrastructure.Persistence;
using Platform.LabVisibility.Domain;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LaboratoryMutationAuditTests
{
    private static readonly Guid Course = Guid.NewGuid();
    private static readonly Guid LaboratoryId = Guid.NewGuid();
    private static readonly Guid TeacherId = Guid.NewGuid();

    [TestCase(LabActions.Create, AuditEventTypes.LaboratoryCreated)]
    [TestCase(LabActions.Rename, AuditEventTypes.LaboratoryRenamed)]
    public async Task Success_WritesOnlyIdentifiers_WithoutCallerSuppliedContext(string action, string eventType)
    {
        var writer = new RecordingWriter();
        await Adapter(writer).RecordAsync(new(action, LaboratoryMutationOutcome.Success, Course, LaboratoryId, null));
        AuditEventDraft draft = writer.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(eventType));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Success));
        Assert.That(draft.CourseId, Is.EqualTo(Course));
        Assert.That(draft.Resource, Is.Null);
        Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string> { ["laboratoryId"] = LaboratoryId.ToString() }));
        Assert.That(writer.Tokens.Single().CanBeCanceled, Is.False);
    }

    [TestCase(LaboratoryMutationOutcome.Denied, AuditOutcome.Denied, "access_denied")]
    [TestCase(LaboratoryMutationOutcome.Failure, AuditOutcome.Failure, "invalid_title")]
    public async Task UnsuccessfulAttempt_RecordsItsRealOutcome(LaboratoryMutationOutcome outcome, AuditOutcome expected, string reason)
    {
        var writer = new RecordingWriter();
        await Adapter(writer).RecordAsync(new(LabActions.Create, outcome, Guid.Empty, null, reason));
        AuditEventDraft draft = writer.Drafts.Single();
        Assert.That(draft.Outcome, Is.EqualTo(expected));
        Assert.That(draft.CourseId, Is.Null);
        Assert.That(draft.Details!.Keys, Is.EquivalentTo(new[] { "reasonCode" }));
        Assert.That(draft.Details["reasonCode"], Is.EqualTo(reason));
    }

    [Test]
    public async Task UnknownAction_IsNotRelabeledAsCreation()
    {
        var writer = new RecordingWriter();
        await Adapter(writer).RecordAsync(new("laboratory.unknown", LaboratoryMutationOutcome.Success, Course, LaboratoryId, null));
        Assert.That(writer.Drafts, Is.Empty);
    }

    [TestCase(AuditWriteStatus.Unavailable)]
    [TestCase(AuditWriteStatus.Rejected)]
    public async Task AuditFailure_DoesNotChangeSuccessfulMutationOrDuplicateIt(AuditWriteStatus auditStatus)
    {
        var writer = new RecordingWriter { Result = auditStatus == AuditWriteStatus.Unavailable
            ? AuditWriteResult.Unavailable() : AuditWriteResult.Rejected(AuditRejectionCode.InvalidContext) };
        var repository = new InMemoryLaboratoryRepository();
        var membership = new InMemoryCourseMembership();
        membership.Set(Course, TeacherId, CourseRole.Teacher);
        var service = new LaboratoryService(repository, membership, TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(),
            new TestLabAccessAudit(), Adapter(writer));

        LabResult created = await service.CreateAsync(Course, "Sensitive title", new Teacher(), CancellationToken.None);
        Assert.That(created.Status, Is.EqualTo(LabResultStatus.Ok));
        LabResult renamed = await service.RenameAsync(created.Laboratory!.Id, "Private title", new Teacher(), CancellationToken.None);
        Assert.That(renamed.Status, Is.EqualTo(LabResultStatus.Ok));
        Assert.That((await repository.GetByIdAsync(created.Laboratory.Id))!.Title, Is.EqualTo("Private title"));
        Assert.That(writer.Drafts, Has.Count.EqualTo(2));
        Assert.That(string.Join(" ", writer.Drafts.SelectMany(draft => draft.Details!.Values)),
            Does.Not.Contain("title"));
    }

    private static AuditLaboratoryMutationAudit Adapter(RecordingWriter writer) =>
        new(writer, NullLogger<AuditLaboratoryMutationAudit>.Instance);

    [TestCase(false)]
    [TestCase(true)]
    public async Task FailedStorage_NeverProducesASuccessEvent(bool rename)
    {
        LaboratoryResult created = Laboratory.Create(Course, "Original", TeacherId);
        Assert.That(created.IsSuccess, Is.True);
        Laboratory lab = created.Laboratory!;
        var mutations = new TestLaboratoryMutationAudit();
        var membership = new InMemoryCourseMembership();
        membership.Set(Course, TeacherId, CourseRole.Teacher);
        var service = new LaboratoryService(new FailedWrites(lab), membership, TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(), new TestLabAccessAudit(), mutations);

        LabResult result = rename
            ? await service.RenameAsync(lab.Id, "Updated", new Teacher(), CancellationToken.None)
            : await service.CreateAsync(Course, "New", new Teacher(), CancellationToken.None);
        Assert.That(result.Status, Is.EqualTo(rename ? LabResultStatus.NotFound : LabResultStatus.StorageFailed));
        Assert.That(mutations.Events.Single().Outcome, Is.EqualTo(LaboratoryMutationOutcome.Failure));
        Assert.That(mutations.Events.Single().LaboratoryId, Is.EqualTo(rename ? (Guid?)lab.Id : null));
    }

    [Test]
    public async Task FailedCreation_OmitsUnpersistedIdFromAuditDraft()
    {
        LaboratoryResult created = Laboratory.Create(Course, "Original", TeacherId);
        Assert.That(created.IsSuccess, Is.True);
        var writer = new RecordingWriter();
        var membership = new InMemoryCourseMembership();
        membership.Set(Course, TeacherId, CourseRole.Teacher);
        var service = new LaboratoryService(new FailedWrites(created.Laboratory!), membership, TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(),
            new TestLabAccessAudit(), Adapter(writer));

        LabResult result = await service.CreateAsync(Course, "Private input", new Teacher(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.StorageFailed));
        AuditEventDraft draft = writer.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.LaboratoryCreated));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(draft.CourseId, Is.EqualTo(Course));
        Assert.That(draft.Resource, Is.Null);
        Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string> { ["reasonCode"] = "storage_failed" }));
    }

    [Test]
    public async Task UnauthenticatedRename_OmitsUnverifiedRouteIdFromAuditDraft()
    {
        LaboratoryResult existing = Laboratory.Create(Course, "Private original", TeacherId);
        Assert.That(existing.IsSuccess, Is.True);
        Laboratory laboratory = existing.Laboratory!;
        var repository = new InMemoryLaboratoryRepository();
        Assert.That((await repository.AddAsync(laboratory)).IsSuccess, Is.True);
        var writer = new RecordingWriter();
        var service = new LaboratoryService(repository, new InMemoryCourseMembership(), TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(),
            new TestLabAccessAudit(), Adapter(writer));

        LabResult result = await service.RenameAsync(laboratory.Id, "Private update",
            new AnonymousIdentityContext(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.Unauthenticated));
        AuditEventDraft draft = writer.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.LaboratoryRenamed));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Denied));
        Assert.That(draft.CourseId, Is.Null);
        Assert.That(draft.Resource, Is.Null);
        Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string> { ["reasonCode"] = "unauthenticated" }));
        Assert.That((await repository.GetByIdAsync(laboratory.Id))!.Title, Is.EqualTo("Private original"));
    }

    [Test]
    public async Task MissingRenameTarget_OmitsUnverifiedRouteIdFromAuditDraft()
    {
        var writer = new RecordingWriter();
        var repository = new InMemoryLaboratoryRepository();
        var service = new LaboratoryService(repository, new InMemoryCourseMembership(), TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(),
            new TestLabAccessAudit(), Adapter(writer));

        LabResult result = await service.RenameAsync(Guid.NewGuid(), "Private update",
            new Teacher(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(LabResultStatus.NotFound));
        AuditEventDraft draft = writer.Drafts.Single();
        Assert.That(draft.EventType, Is.EqualTo(AuditEventTypes.LaboratoryRenamed));
        Assert.That(draft.Outcome, Is.EqualTo(AuditOutcome.Failure));
        Assert.That(draft.CourseId, Is.Null);
        Assert.That(draft.Resource, Is.Null);
        Assert.That(draft.Details, Is.EquivalentTo(new Dictionary<string, string> { ["reasonCode"] = "not_found" }));
        Assert.That(await repository.ListAsync(), Is.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DeniedMutation_RecordsOneAccessDecisionAndOneOperationOutcome(bool rename)
    {
        var writer = new RecordingWriter();
        var repository = new InMemoryLaboratoryRepository();
        var membership = new InMemoryCourseMembership();
        LaboratoryResult existing = Laboratory.Create(Course, "Private original", Guid.NewGuid());
        Assert.That(existing.IsSuccess, Is.True);
        Laboratory laboratory = existing.Laboratory!;
        Assert.That((await repository.AddAsync(laboratory)).IsSuccess, Is.True);
        if (rename)
            membership.Set(Course, TeacherId, CourseRole.Teacher);
        var service = new LaboratoryService(repository, membership, TimeProvider.System,
            NullLogger<LaboratoryService>.Instance, new InMemoryLabPublicContentReader(),
            new AuditLabAccessAudit(writer, NullLogger<AuditLabAccessAudit>.Instance), Adapter(writer));

        LabResult result = rename
            ? await service.RenameAsync(laboratory.Id, "Private update", new Teacher(), CancellationToken.None)
            : await service.CreateAsync(Course, "Private input", new Teacher(), CancellationToken.None);

        Assert.That(result.Status, Is.EqualTo(rename ? LabResultStatus.NotFound : LabResultStatus.Forbidden));
        Assert.That(writer.Drafts.Select(draft => draft.EventType), Is.EqualTo(new[] {
            AuditEventTypes.AccessDenied, rename ? AuditEventTypes.LaboratoryRenamed : AuditEventTypes.LaboratoryCreated }));
        Assert.That(writer.Drafts.Select(draft => draft.Outcome), Has.All.EqualTo(AuditOutcome.Denied));
        Assert.That(writer.Drafts[1].Details!["reasonCode"], Is.EqualTo("access_denied"));
        if (rename)
            Assert.That(writer.Drafts[1].Details!["laboratoryId"], Is.EqualTo(laboratory.Id.ToString()));
        Assert.That((await repository.GetByIdAsync(laboratory.Id))!.Title, Is.EqualTo("Private original"));
        Assert.That(string.Join(" ", writer.Drafts.SelectMany(draft => draft.Details!.Values)), Does.Not.Contain("Private"));
    }

    private sealed class FailedWrites(Laboratory laboratory) : ILaboratoryRepository
    {
        public Task<RepositoryResult> AddAsync(Laboratory value, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult.InvalidInput);
        public Task<RepositoryResult> UpdateAsync(Laboratory value, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult.NotFound);
        public Task<Laboratory?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult<Laboratory?>(id == laboratory.Id
                ? Laboratory.Rehydrate(laboratory.Id, laboratory.CourseId, laboratory.Title, laboratory.Status,
                    laboratory.CreatedBy, laboratory.CreatedAt).Laboratory : null);
        public Task<IReadOnlyList<Laboratory>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Laboratory>>([]);
        public Task<RepositoryResult<LabRevision>> AddRevisionAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult<LabRevision>.NotFound);
        public Task<RepositoryResult<IReadOnlyList<LabRevision>>> GetRevisionsAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(RepositoryResult<IReadOnlyList<LabRevision>>.NotFound);
    }

    private sealed class Teacher : IIdentityContext
    {
        public bool IsAuthenticated => true;
        public string UserId => TeacherId.ToString();
        public PlatformRole? Role => PlatformRole.Teacher;
    }

    private sealed class RecordingWriter : IAuditWriter
    {
        public List<AuditEventDraft> Drafts { get; } = [];
        public List<CancellationToken> Tokens { get; } = [];
        public AuditWriteResult Result { get; init; } = AuditWriteResult.Recorded(Guid.NewGuid());
        public ValueTask<AuditWriteResult> WriteAsync(AuditEventDraft draft, CancellationToken cancellationToken = default)
        {
            Drafts.Add(draft);
            Tokens.Add(cancellationToken);
            return ValueTask.FromResult(Result);
        }
    }
}
