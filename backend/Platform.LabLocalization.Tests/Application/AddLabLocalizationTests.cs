using Platform.LabLocalization.Application;
using Platform.LabLocalization.Domain;
using Platform.LabLocalization.Infrastructure;
using Platform.LabLocalization.Tests.Fakes;

namespace Platform.LabLocalization.Tests.Application;

using LabLocalization = Platform.LabLocalization.Domain.LabLocalization;

[TestFixture]
public class AddLabLocalizationTests
{
    private static readonly Guid TeacherId = Guid.NewGuid();
    private static readonly Guid StudentId = Guid.NewGuid();
    private static readonly Guid LabId = Guid.NewGuid();
    private static readonly Guid RevisionId = Guid.NewGuid();
    private const string EvaluatorVersion = "evaluator-v1";
    private static readonly RevisionInfo Draft =
        new(RevisionId, EvaluatorVersion, new RevisionText("Kontrola pristupa", "Opis", "Uputstvo"), IsDraft: true);

    private FakeRevisionReader _revisions = null!;
    private InMemoryLabLocalizationRepository _localizations = null!;
    private FakeLocalizationAudit _audit = null!;
    private AddLabLocalization _add = null!;

    [SetUp]
    public void SetUp()
    {
        _revisions = new FakeRevisionReader();
        _revisions.Add(LabId, Draft);
        _localizations = new InMemoryLabLocalizationRepository();
        _audit = new FakeLocalizationAudit();
        _add = new AddLabLocalization(new FakeLocalizationAccess(TeacherId), _revisions, _localizations, _audit);
    }

    private Task<LocalizationResult<LabLocalization>> Add(Guid actorId, string? language = "en", string? title = "Access control", Guid? labId = null, Guid? revisionId = null) =>
        _add.ExecuteAsync(actorId, labId ?? LabId, revisionId ?? RevisionId, language, title, "Description", "Instructions");

    private static async Task<string?> CodeOf(Task<LocalizationResult<LabLocalization>> add) => (await add).Error;

    private async Task AssertNothingStored()
    {
        Assert.That(await _localizations.GetAsync(RevisionId, LabLanguage.En), Is.Null);
        Assert.That(await _localizations.GetAsync(RevisionId, LabLanguage.Sr), Is.Null);
        Assert.That(_audit.Recorded, Is.Empty, "nothing stored, so no success record");
    }

    [Test]
    public async Task Teacher_adds_a_translation_and_it_can_be_read_on_the_same_revision_and_evaluator()
    {
        var added = await Add(TeacherId, "en", "Access control");
        _revisions.SetCurrent(LabId, Draft);

        var content = (await new GetLabContent(_revisions, _localizations).ExecuteAsync(LabId, "en")).Value!;

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(content.Title, Is.EqualTo("Access control"));
        Assert.That(content.Language, Is.EqualTo(LabLanguage.En));
        Assert.That(content.RevisionId, Is.EqualTo(RevisionId));
        Assert.That(content.EvaluatorVersion, Is.EqualTo(EvaluatorVersion));
    }

    [Test]
    public async Task Student_cannot_add_a_translation()
    {
        Assert.That(await CodeOf(Add(StudentId)), Is.EqualTo(LocalizationErrorCodes.Forbidden));

        await AssertNothingStored();
    }

    [Test]
    public async Task Unknown_actor_cannot_add_a_translation()
    {
        Assert.That(await CodeOf(Add(Guid.Empty)), Is.EqualTo(LocalizationErrorCodes.Forbidden));

        await AssertNothingStored();
    }

    [Test]
    public async Task Student_gets_the_same_answer_for_a_revision_that_does_not_exist()
    {
        Assert.That(await CodeOf(Add(StudentId, revisionId: Guid.NewGuid())), Is.EqualTo(LocalizationErrorCodes.Forbidden));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("xx")]
    [TestCase("1")]
    public async Task Language_must_be_stated_and_supported(string? language)
    {
        Assert.That(await CodeOf(Add(TeacherId, language)), Is.EqualTo(LocalizationErrorCodes.InvalidLanguage));

        await AssertNothingStored();
    }

    [TestCase("sr")]
    [TestCase("SR")]
    public async Task Serbian_is_the_revision_text_and_cannot_be_added_as_a_translation(string language)
    {
        Assert.That(await CodeOf(Add(TeacherId, language)), Is.EqualTo(LocalizationErrorCodes.InvalidLanguage));

        await AssertNothingStored();
    }

    [Test]
    public async Task Published_revision_cannot_be_translated()
    {
        _revisions.SetCurrent(LabId, Draft);

        Assert.That(await CodeOf(Add(TeacherId)), Is.EqualTo(LocalizationErrorCodes.RevisionNotDraft));

        await AssertNothingStored();
    }

    [Test]
    public async Task Revision_that_does_not_exist_is_not_found()
    {
        Assert.That(await CodeOf(Add(TeacherId, revisionId: Guid.NewGuid())), Is.EqualTo(LocalizationErrorCodes.NotFound));
    }

    [Test]
    public async Task Revision_of_another_laboratory_is_not_found()
    {
        Assert.That(await CodeOf(Add(TeacherId, labId: Guid.NewGuid())), Is.EqualTo(LocalizationErrorCodes.NotFound));

        await AssertNothingStored();
    }

    [Test]
    public async Task Invalid_text_is_rejected_and_nothing_is_stored()
    {
        Assert.That(await CodeOf(Add(TeacherId, title: "")), Is.EqualTo(LocalizationErrorCodes.InvalidTitle));

        await AssertNothingStored();
    }

    [Test]
    public async Task Second_translation_in_the_same_language_does_not_overwrite_the_first()
    {
        await Add(TeacherId, "en", "First");

        Assert.That(await CodeOf(Add(TeacherId, "en", "Second")), Is.EqualTo(LocalizationErrorCodes.Conflict));
        Assert.That((await _localizations.GetAsync(RevisionId, LabLanguage.En))!.Title, Is.EqualTo("First"));
    }

    [Test]
    public async Task Stored_translation_is_recorded_in_the_audit_log_once()
    {
        var added = await Add(TeacherId, "en", "Access control");

        Assert.That(added.IsSuccess, Is.True);
        Assert.That(_audit.Recorded, Has.Count.EqualTo(1));
        var (labId, translation) = _audit.Recorded.Single();
        Assert.That(labId, Is.EqualTo(LabId));
        Assert.That((translation.RevisionId, translation.Language), Is.EqualTo((RevisionId, LabLanguage.En)));
    }

    [Test]
    public async Task Conflicting_second_translation_is_not_recorded_as_a_success()
    {
        await Add(TeacherId, "en", "First");

        await Add(TeacherId, "en", "Second");

        Assert.That(_audit.Recorded, Has.Count.EqualTo(1));
        Assert.That(_audit.Recorded.Single().Translation.Title, Is.EqualTo("First"));
    }
}
