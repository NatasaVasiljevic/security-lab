using Platform.Authoring.Application;
using Platform.Authoring.Domain;
using Platform.Authoring.Infrastructure;
using Platform.Authoring.Tests.Fakes;
using Platform.Authoring.Tests.Support;

namespace Platform.Authoring.Tests.Application;

/// <summary>
/// Use-case level tests for AUT-01 and AUT-06, including the negative access paths
/// (a student or another teacher must never create, read the existence of, or change a draft).
/// </summary>
[TestFixture]
public class DraftServiceTests
{
    private readonly Guid _author = Guid.NewGuid();
    private readonly Guid _otherAuthor = Guid.NewGuid();
    private readonly Guid _student = Guid.NewGuid();

    private InMemoryDraftRepository _drafts = null!;
    private DraftService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _drafts = new InMemoryDraftRepository();
        _service = new DraftService(_drafts, new BuiltInTemplateRepository(),
            new FakeAuthoringAccess(_drafts, _author, _otherAuthor), FakeLaboratoryDirectory.AllowAll());
    }

    private static LabContent Content(string title = "Lab one") => LabContent.Create(title, "Goal", LabType.AccessControl).Value();

    //verify success before accessing its value
    private static T Succeeded<T>(AuthoringResult<T> result)
    {
        Assert.That(result, Is.InstanceOf<AuthoringResult<T>.Success>());
        return ((AuthoringResult<T>.Success)result).value;
    }
    // ---------- AUT-01: create and edit ----------

    [Test]
    public async Task Author_can_create_a_draft_and_it_is_stored()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));

        var stored = (await _drafts.GetAsync(draft.Id)).Value();
        Assert.That(stored.OwnerId, Is.EqualTo(_author));
        Assert.That(stored.Content.Title, Is.EqualTo("Lab one"));
    }

    [Test]
    public async Task Actor_without_authoring_rights_cannot_create_and_nothing_is_stored()
    {
        var result = await _service.CreateDraftAsync(_student, Guid.NewGuid(), Content());

        //denied creation returns a failure and stores nothing
        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden)));
        Assert.That(_drafts.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task Empty_actor_is_always_forbidden_even_when_the_policy_would_allow_everything()
    {
        var service = new DraftService(_drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), FakeLaboratoryDirectory.AllowAll());
        var result = await service.CreateDraftAsync(Guid.Empty, Guid.NewGuid(), Content());

        //an empty identity is rejected even when the policy allows access
        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden)));
        Assert.That(_drafts.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task Owner_can_edit_and_the_change_is_persisted_with_a_new_version()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));
        var edited = Succeeded(await _service.EditDraftAsync(
            _author, draft.Id, 1, Content("Renamed")));

        Assert.That(edited.Version, Is.EqualTo(2));

        var stored = _drafts.Peek(draft.Id)!;
        Assert.That(stored.Content.Title, Is.EqualTo("Renamed"));
        Assert.That(stored.Version, Is.EqualTo(2));
    }

    [Test]
    public async Task Another_author_cannot_edit_the_draft_and_it_stays_unchanged()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));
        var result = await _service.EditDraftAsync(
            _otherAuthor, draft.Id, 1, Content("Hijacked"));

        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden)));

        var stored = _drafts.Peek(draft.Id)!;
        Assert.That(stored.Content.Title, Is.EqualTo("Lab one"));
        Assert.That(stored.Version, Is.EqualTo(1));
    }

     [Test]
    public async Task A_student_cannot_edit_a_draft()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));
        var result = await _service.EditDraftAsync(
            _student, draft.Id, 1, Content("Nope"));

        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden)));
        Assert.That(_drafts.Peek(draft.Id)!.Content.Title, Is.EqualTo("Lab one"));
        Assert.That(_drafts.Peek(draft.Id)!.Version, Is.EqualTo(1));
    }

     [Test]
    public async Task Denial_is_identical_for_a_missing_draft_and_someone_elses_draft_so_ids_cannot_be_probed()
    {
        var existing = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));

        var foreign = await _service.EditDraftAsync(
            _otherAuthor, existing.Id, 1, Content("x"));
        var missing = await _service.EditDraftAsync(
            _otherAuthor, Guid.NewGuid(), 1, Content("x"));

        Assert.That(foreign, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Forbidden)));
        Assert.That(missing, Is.EqualTo(foreign));
    }

    [Test]
    public async Task Editing_a_missing_draft_is_not_found_once_access_is_granted()
    {
        var service = new DraftService(
            _drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), FakeLaboratoryDirectory.AllowAll());

        var result = await service.EditDraftAsync(
            _author, Guid.NewGuid(), 1, Content());

        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.NotFound)));
        Assert.That(_drafts.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task Stale_edit_conflicts_and_does_not_overwrite_newer_work()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));
        Succeeded(await _service.EditDraftAsync(
            _author, draft.Id, 1, Content("Newer work")));

        var result = await _service.EditDraftAsync(
            _author, draft.Id, 1, Content("Stale tab"));

        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.Conflict)));
        Assert.That(_drafts.Peek(draft.Id)!.Content.Title, Is.EqualTo("Newer work"));
        Assert.That(_drafts.Peek(draft.Id)!.Version, Is.EqualTo(2));
    }

    [Test]
    public async Task Identical_edit_is_a_no_op_and_does_not_bump_the_stored_version()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content()));
        var edited = Succeeded(await _service.EditDraftAsync(
            _author, draft.Id, 1, Content()));

        Assert.That(edited.Version, Is.EqualTo(1));
        Assert.That(_drafts.Peek(draft.Id)!.Version, Is.EqualTo(1));
    }

    [Test]
    public async Task Draft_in_review_is_rejected_by_the_service()
    {
        var inReview = LabDraft.Rehydrate(
            Guid.NewGuid(), _author, null, DraftStatus.InReview,
            Content(), version: 2, labId: Guid.NewGuid()).Value();

        (await _drafts.AddAsync(inReview)).AssertSuccess();

        var result = await _service.EditDraftAsync(
            _author, inReview.Id, 2, Content("Late change"));

        Assert.That(result, Is.EqualTo(
            new AuthoringResult<LabDraft>.Failure(AuthoringErrorCodes.DraftNotEditable)));
        Assert.That(_drafts.Peek(inReview.Id)!.Content.Title, Is.EqualTo("Lab one"));
        Assert.That(_drafts.Peek(inReview.Id)!.Version, Is.EqualTo(2));
    }

    [Test]
    public async Task Content_captured_before_an_edit_is_not_changed_by_it()
    {
        var draft = Succeeded(await _service.CreateDraftAsync(_author, Guid.NewGuid(), Content("Original")));
        var captured = _drafts.Peek(draft.Id)!.Content; // what a published snapshot would hold

        await _service.EditDraftAsync(_author, draft.Id, 1, Content("Edited later"));

        Assert.That(captured.Title, Is.EqualTo("Original"));
    }

    // ---------- AUT-06: templates ----------

    [Test]
    public async Task Draft_from_template_gets_a_new_id_and_the_template_content()
    {
        var template = BuiltInTemplates.All.First(t => t.Id == BuiltInTemplates.AccessControlId);

        var draft = (await _service.CreateDraftFromTemplateAsync(_author, template.Id, Guid.NewGuid())).Value();

        Assert.That(draft.Id, Is.Not.EqualTo(template.Id));
        Assert.That(draft.OwnerId, Is.EqualTo(_author));
        Assert.That(draft.SourceTemplateId, Is.EqualTo(template.Id));
        Assert.That(draft.Content, Is.EqualTo(template.Content));
        Assert.That(_drafts.Peek(draft.Id), Is.Not.Null);
    }

    [Test]
    public async Task Editing_a_draft_made_from_a_template_leaves_the_template_untouched()
    {
        var repo = new BuiltInTemplateRepository();
        var before = await repo.GetAsync(BuiltInTemplates.LogAnalysisId);
        var draft = (await _service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.LogAnalysisId, Guid.NewGuid())).Value();

        await _service.EditDraftAsync(_author, draft.Id, 1, Content("Completely my own lab"));

        var after = await repo.GetAsync(BuiltInTemplates.LogAnalysisId);
        Assert.That(after!.Content, Is.EqualTo(before!.Content));
        Assert.That(after.Name, Is.EqualTo(before.Name));
    }

    [Test]
    public async Task Each_copy_of_a_template_is_a_separate_draft()
    {
        var first = (await _service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.SecureConfigurationId, Guid.NewGuid())).Value();
        var second = (await _service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.SecureConfigurationId, Guid.NewGuid())).Value();

        Assert.That(first.Id, Is.Not.EqualTo(second.Id));
        Assert.That(_drafts.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task Unknown_template_is_not_found()
    {
        Assert.That((await _service.CreateDraftFromTemplateAsync(_author, Guid.NewGuid(), Guid.NewGuid())).Code(),
            Is.EqualTo(AuthoringErrorCodes.NotFound));
        Assert.That(_drafts.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task Actor_without_authoring_rights_cannot_copy_a_template_and_nothing_is_stored()
    {
        Assert.That((await _service.CreateDraftFromTemplateAsync(_student, BuiltInTemplates.AccessControlId, Guid.NewGuid())).Code(),
            Is.EqualTo(AuthoringErrorCodes.Forbidden));
        Assert.That(_drafts.Count, Is.EqualTo(0));
    }

    // ---------- Laboratory (LabId = Laboratory.Id) ----------

    [Test]
    public async Task A_draft_gets_exactly_the_lab_id_of_the_laboratory_it_was_created_for()
    {
        var labId = Guid.NewGuid();

        var draft = Succeeded(await _service.CreateDraftAsync(_author, labId, Content()));

        Assert.That(draft.LabId, Is.EqualTo(labId));
        Assert.That(_drafts.Peek(draft.Id)!.LabId, Is.EqualTo(labId));
    }

    [Test]
    public async Task A_template_copy_gets_the_lab_id_of_the_laboratory_it_was_created_for()
    {
        var labId = Guid.NewGuid();

        var draft = (await _service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.AccessControlId, labId)).Value();

        Assert.That(draft.LabId, Is.EqualTo(labId));
        Assert.That(draft.SourceTemplateId, Is.EqualTo(BuiltInTemplates.AccessControlId));
    }

    [Test]
    public async Task A_laboratory_the_directory_does_not_know_is_rejected_and_nothing_is_stored()
    {
        var directory = FakeLaboratoryDirectory.Empty();
        var service = new DraftService(_drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), directory);

        var created = await service.CreateDraftAsync(_author, Guid.NewGuid(), Content());
        var copied = await service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.AccessControlId, Guid.NewGuid());

        Assert.That(created.Code(), Is.EqualTo(AuthoringErrorCodes.LaboratoryNotFound));
        Assert.That(copied.Code(), Is.EqualTo(AuthoringErrorCodes.LaboratoryNotFound));
        Assert.That(_drafts.Count, Is.Zero);
    }

    [Test]
    public async Task The_directory_is_asked_about_the_calling_author_and_the_laboratory()
    {
        var labId = Guid.NewGuid();
        var directory = FakeLaboratoryDirectory.Empty().Allow(_author, labId);
        var service = new DraftService(_drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), directory);

        Assert.That((await service.CreateDraftAsync(_otherAuthor, labId, Content())).Code(), Is.EqualTo(AuthoringErrorCodes.LaboratoryNotFound));
        Succeeded(await service.CreateDraftAsync(_author, labId, Content()));
    }

    [Test]
    public async Task An_empty_lab_id_is_invalid_and_the_directory_is_not_asked()
    {
        var directory = FakeLaboratoryDirectory.AllowAll();
        var service = new DraftService(_drafts, new BuiltInTemplateRepository(), new AllowAllAccess(), directory);

        var result = await service.CreateDraftAsync(_author, Guid.Empty, Content());

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.InvalidId));
        Assert.That(directory.Calls, Is.Zero);
    }

    [Test]
    public async Task Authorization_is_decided_before_the_directory_is_asked()
    {
        var directory = FakeLaboratoryDirectory.AllowAll();
        var service = new DraftService(_drafts, new BuiltInTemplateRepository(), new FakeAuthoringAccess(_drafts, _author, _otherAuthor), directory);

        var result = await service.CreateDraftAsync(_student, Guid.NewGuid(), Content());

        Assert.That(result.Code(), Is.EqualTo(AuthoringErrorCodes.Forbidden));
        Assert.That(directory.Calls, Is.Zero);
    }

    [Test]
    public async Task A_laboratory_can_have_only_one_draft()
    {
        var labId = Guid.NewGuid();
        Succeeded(await _service.CreateDraftAsync(_author, labId, Content("First")));

        var second = await _service.CreateDraftAsync(_author, labId, Content("Second"));
        var copy = await _service.CreateDraftFromTemplateAsync(_author, BuiltInTemplates.AccessControlId, labId);

        Assert.That(second.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
        Assert.That(copy.Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
        Assert.That(_drafts.Count, Is.EqualTo(1));
    }
}
