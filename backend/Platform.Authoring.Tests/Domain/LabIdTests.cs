using Platform.Authoring.Application;
using Platform.Authoring.Domain;
using Platform.Authoring.Infrastructure;
using Platform.Authoring.Tests.Fakes;
using Platform.Authoring.Tests.Support;

namespace Platform.Authoring.Tests.Domain;

/// <summary>
/// KT2 (AUT-01, AUT-06): every draft has a stable LabId that is created with the draft or the template copy
/// and never changes, so revisions and publication can refer to the laboratory by it.
/// </summary>
[TestFixture]
public class LabIdTests
{
    private readonly Guid _author = Guid.NewGuid();

    private static LabContent Content(string title = "Lab one") => LabContent.Create(title, "Goal", LabType.AccessControl).Value();

    private static DraftService NewService(IDraftRepository drafts) =>
        new(drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), FakeLaboratoryDirectory.AllowAll());

    [Test]
    public void A_new_draft_gets_a_lab_id_different_from_its_own_id()
    {
        var draft = LabDraft.Create(Guid.NewGuid(), _author, Content()).Value();

        Assert.That(draft.LabId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(draft.LabId, Is.Not.EqualTo(draft.Id));
    }

    [Test]
    public void Two_new_drafts_get_different_lab_ids()
    {
        var first = LabDraft.Create(Guid.NewGuid(), _author, Content()).Value();
        var second = LabDraft.Create(Guid.NewGuid(), _author, Content()).Value();

        Assert.That(first.LabId, Is.Not.EqualTo(second.LabId));
    }

    [Test]
    public void A_given_lab_id_is_kept_and_an_empty_one_is_rejected()
    {
        var labId = Guid.NewGuid();

        Assert.That(LabDraft.Create(Guid.NewGuid(), _author, Content(), labId: labId).Value().LabId, Is.EqualTo(labId));
        Assert.That(LabDraft.Create(Guid.NewGuid(), _author, Content(), labId: Guid.Empty).Code(),
            Is.EqualTo(AuthoringErrorCodes.InvalidId));
        Assert.That(LabDraft.Rehydrate(Guid.NewGuid(), _author, null, DraftStatus.Draft, Content(), 1, Guid.Empty).Code(),
            Is.EqualTo(AuthoringErrorCodes.InvalidId));
    }

    [Test]
    public void Editing_never_changes_the_lab_id()
    {
        var draft = LabDraft.Create(Guid.NewGuid(), _author, Content()).Value();
        var labId = draft.LabId;

        draft.Edit(Content("Changed"), expectedVersion: 1).Value();
        draft.Edit(Content("Changed again"), expectedVersion: 2).Value();

        Assert.That(draft.Version, Is.EqualTo(3));
        Assert.That(draft.LabId, Is.EqualTo(labId));
    }

    [Test]
    public void Rehydrating_keeps_the_stored_lab_id()
    {
        var labId = Guid.NewGuid();

        var draft = LabDraft.Rehydrate(Guid.NewGuid(), _author, null, DraftStatus.Draft, Content(), 5, labId).Value();

        Assert.That(draft.LabId, Is.EqualTo(labId));
    }

    [Test]
    public async Task A_draft_created_through_the_service_keeps_its_lab_id_through_edits_and_reads()
    {
        var store = new InMemoryDraftStore();
        var service = NewService(store);

        var created = (await service.CreateDraftAsync(_author, Guid.NewGuid(), Content())).Value();
        var edited = (await service.EditDraftAsync(
            _author, created.Id, 1, Content("Edited"))).Value();
        var read = (await store.GetAsync(created.Id)).Value();

        Assert.That(created.LabId, Is.Not.EqualTo(Guid.Empty));
        Assert.That(edited.LabId, Is.EqualTo(created.LabId));
        Assert.That(read.LabId, Is.EqualTo(created.LabId));
    }

    [Test]
    public async Task Every_template_copy_gets_its_own_lab_id_and_the_template_has_none_to_share()
    {
        var store = new InMemoryDraftStore();
        var service = NewService(store);

        var first = (await service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.AccessControlId, Guid.NewGuid())).Value();
        var second = (await service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.AccessControlId, Guid.NewGuid())).Value();

        Assert.That(first.LabId, Is.Not.EqualTo(second.LabId));
        Assert.That(first.LabId, Is.Not.EqualTo(BuiltInTemplates.AccessControlId));
        Assert.That(first.LabId, Is.Not.EqualTo(first.Id));
        Assert.That((await store.GetAsync(first.Id)).Value().LabId, Is.EqualTo(first.LabId));
    }

    [Test]
    public async Task The_in_memory_store_lists_only_the_owners_drafts()
    {
        var store = new InMemoryDraftStore();
        var service = NewService(store);
        var other = Guid.NewGuid();
        var mine = (await service.CreateDraftAsync(_author, Guid.NewGuid(), Content("Mine"))).Value();
        await service.CreateDraftAsync(other, Guid.NewGuid(), Content("Not mine"));

        var list = (await store.ListByOwnerAsync(_author)).Value();

        Assert.That(list.Select(d => d.Id), Is.EqualTo(new[] { mine.Id }));
    }
}
