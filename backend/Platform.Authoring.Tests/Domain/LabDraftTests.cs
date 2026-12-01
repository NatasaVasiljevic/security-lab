using Platform.Authoring.Domain;
using Platform.Authoring.Tests.Support;

namespace Platform.Authoring.Tests.Domain;

/// <summary>AUT-01: a draft can be created and changed without affecting existing attempts.</summary>
[TestFixture]
public class LabDraftTests
{
    private static LabContent Content(string title = "Lab one", string goal = "Goal") =>
        LabContent.Create(title, goal, LabType.AccessControl).Value();

    private static LabDraft NewDraft() => LabDraft.Create(Guid.NewGuid(), Guid.NewGuid(), Content()).Value();

    [Test]
    public void New_draft_is_in_draft_state_with_version_one()
    {
        var owner = Guid.NewGuid();
        var draft = LabDraft.Create(Guid.NewGuid(), owner, Content()).Value();

        Assert.That(draft.Status, Is.EqualTo(DraftStatus.Draft));
        Assert.That(draft.Version, Is.EqualTo(1));
        Assert.That(draft.OwnerId, Is.EqualTo(owner));
        Assert.That(draft.SourceTemplateId, Is.Null);
    }

    [Test]
    public void Empty_draft_or_owner_id_is_rejected()
    {
        Assert.That(LabDraft.Create(Guid.Empty, Guid.NewGuid(), Content()).Code(), Is.EqualTo(AuthoringErrorCodes.InvalidId));
        Assert.That(LabDraft.Create(Guid.NewGuid(), Guid.Empty, Content()).Code(), Is.EqualTo(AuthoringErrorCodes.InvalidId));
    }

    [Test]
    public void Edit_replaces_content_and_bumps_version()
    {
        var draft = NewDraft();

        var changed = draft.Edit(Content("Renamed"), expectedVersion: 1).Value();

        Assert.That(changed, Is.True);
        Assert.That(draft.Content.Title, Is.EqualTo("Renamed"));
        Assert.That(draft.Version, Is.EqualTo(2));
    }

    [Test]
    public void Edit_with_identical_content_changes_nothing()
    {
        var draft = NewDraft();

        var changed = draft.Edit(Content(), expectedVersion: 1).Value();

        Assert.That(changed, Is.False);
        Assert.That(draft.Version, Is.EqualTo(1));
    }

    [Test]
    public void Edit_with_a_stale_version_conflicts_and_keeps_current_content()
    {
        var draft = NewDraft();
        draft.Edit(Content("First"), expectedVersion: 1).Value();

        var code = draft.Edit(Content("Stale writer"), expectedVersion: 1).Code();

        Assert.That(code, Is.EqualTo(AuthoringErrorCodes.Conflict));
        Assert.That(draft.Content.Title, Is.EqualTo("First"));
        Assert.That(draft.Version, Is.EqualTo(2));
    }

    [Test]
    public void Edit_with_a_version_from_the_future_conflicts_too()
    {
        var draft = NewDraft();

        Assert.That(draft.Edit(Content("Other"), expectedVersion: 5).Code(), Is.EqualTo(AuthoringErrorCodes.Conflict));
    }

    [Test]
    public void Draft_in_review_cannot_be_edited()
    {
        var draft = LabDraft.Rehydrate(Guid.NewGuid(), Guid.NewGuid(), null, DraftStatus.InReview, Content(), version: 3, labId: Guid.NewGuid()).Value();

        Assert.That(draft.Edit(Content("Sneaky"), expectedVersion: 3).Code(), Is.EqualTo(AuthoringErrorCodes.DraftNotEditable));
        Assert.That(draft.Content.Title, Is.EqualTo("Lab one"));
        Assert.That(draft.Version, Is.EqualTo(3));
    }

    [Test]
    public void Editing_a_draft_does_not_alter_content_captured_earlier()
    {
        // A revision snapshot (REV-01) captures the content object. Because LabContent is immutable,
        // later draft edits can only replace the draft's reference, never change the captured value.
        var draft = NewDraft();
        var captured = draft.Content;

        draft.Edit(Content("Edited afterwards", "New goal"), expectedVersion: 1).Value();

        Assert.That(captured.Title, Is.EqualTo("Lab one"));
        Assert.That(captured.Goal, Is.EqualTo("Goal"));
        Assert.That(draft.Content.Title, Is.EqualTo("Edited afterwards"));
    }

    [Test]
    public void Rehydrate_rejects_impossible_stored_state()
    {
        Assert.That(LabDraft.Rehydrate(Guid.NewGuid(), Guid.NewGuid(), null, DraftStatus.Draft, Content(), version: 0, labId: Guid.NewGuid()).Code(),
            Is.EqualTo(AuthoringErrorCodes.InvalidVersion));
        Assert.That(LabDraft.Rehydrate(Guid.NewGuid(), Guid.NewGuid(), null, (DraftStatus)42, Content(), version: 1, labId: Guid.NewGuid()).Code(),
            Is.EqualTo(AuthoringErrorCodes.InvalidVersion));
    }

    [Test]
    public void Invalid_input_is_reported_as_a_result_and_never_thrown()
    {
        var draft = NewDraft();

        Assert.DoesNotThrow(() => LabDraft.Create(Guid.Empty, Guid.Empty, Content()));
        Assert.DoesNotThrow(() => LabDraft.Rehydrate(Guid.NewGuid(), Guid.NewGuid(), null, (DraftStatus)42, Content(), 0, Guid.Empty));
        Assert.DoesNotThrow(() => draft.Edit(Content("Other"), expectedVersion: 99));
    }
}
