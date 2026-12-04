using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;

namespace Platform.Laboratories.IntegrationTests.Lab01Storage;

// LAB-01 (KT2): jedan ugovor za svaku implementaciju ILaboratoryRepository.
// Isti testovi se pokrecu nad memorijom i nad PostgreSQL-om; ako obe prodju,
// implementacije su zamenljive i ostatak sistema ne zavisi od toga koja je ispod.
// Ugovor zna samo za interfejs, nikad za konkretnu klasu.
public abstract class LaboratoryRepositoryContract
{
    private static readonly TimeSpan StoredTimePrecision = TimeSpan.FromMilliseconds(1);

    private readonly Guid _teacherId = Guid.NewGuid();
    private readonly Guid _courseId = Guid.NewGuid();

    private ILaboratoryRepository _repository = null!;

    // Prazno skladiste za jedan test.
    protected abstract ILaboratoryRepository CreateRepository();

    // Novi pristup ISTOM skladistu (za bazu: nova veza i novi kontekst).
    // Koristi se za citanje posle upisa, da se dokaze da je podatak zaista sacuvan,
    // i za upis koji stize iz drugog zahteva (npr. dupli ID).
    protected abstract ILaboratoryRepository Reopen();

    [SetUp]
    public void OpenRepository()
    {
        _repository = CreateRepository();
    }

    private Laboratory NewLaboratory(string title = "SQL injection") =>
        RequireLaboratory(Laboratory.Create(_courseId, title, _teacherId));

    private static Laboratory RequireLaboratory(LaboratoryResult result)
    {
        Assert.That(result.IsSuccess, Is.True, $"Laboratory fixture failed: {result.Error}");
        Assert.That(result.Error, Is.Null);
        return result.Laboratory!;
    }

    private async Task<Laboratory> AddLaboratoryAsync(string title = "SQL injection")
    {
        Laboratory laboratory = NewLaboratory(title);
        RepositoryResult added = await _repository.AddAsync(laboratory);
        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.Ok));
        return laboratory;
    }

    private async Task<LabRevision> AddRevisionAsync(Guid laboratoryId)
    {
        RepositoryResult<LabRevision> added = await _repository.AddRevisionAsync(laboratoryId);
        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.Ok));
        return added.Value!;
    }

    private static async Task<IReadOnlyList<LabRevision>> RevisionsAsync(ILaboratoryRepository repository, Guid laboratoryId)
    {
        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await repository.GetRevisionsAsync(laboratoryId);
        Assert.That(revisions.Status, Is.EqualTo(RepositoryStatus.Ok));
        return revisions.Value!;
    }

    [Test]
    public async Task Add_ThenReadAgain_ReturnsSameLaboratory()
    {
        Laboratory laboratory = await AddLaboratoryAsync();

        Laboratory? stored = await Reopen().GetByIdAsync(laboratory.Id);

        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(laboratory.Id));
            Assert.That(stored.CourseId, Is.EqualTo(_courseId));
            Assert.That(stored.Title, Is.EqualTo("SQL injection"));
            Assert.That(stored.Status, Is.EqualTo(LabStatus.Draft));
            Assert.That(stored.CreatedBy, Is.EqualTo(_teacherId));
            Assert.That((stored.CreatedAt - laboratory.CreatedAt).Duration(), Is.LessThan(StoredTimePrecision));
        });
    }

    [Test]
    public async Task Rename_KeepsIdAndChangesOnlyTitle()
    {
        Laboratory laboratory = await AddLaboratoryAsync("Stari naslov");

        Assert.That(laboratory.Rename("Novi naslov").IsSuccess, Is.True);
        RepositoryResult updated = await _repository.UpdateAsync(laboratory);

        Laboratory? stored = await Reopen().GetByIdAsync(laboratory.Id);
        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.Ok));
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(laboratory.Id));
            Assert.That(stored.Title, Is.EqualTo("Novi naslov"));
            Assert.That(stored.CourseId, Is.EqualTo(_courseId));
            Assert.That(stored.CreatedBy, Is.EqualTo(_teacherId));
            Assert.That((stored.CreatedAt - laboratory.CreatedAt).Duration(), Is.LessThan(StoredTimePrecision));
        });
    }

    [Test]
    public async Task AddRevision_NumbersFromOneAndPointsToSameLaboratory()
    {
        Laboratory laboratory = await AddLaboratoryAsync();

        LabRevision first = await AddRevisionAsync(laboratory.Id);
        LabRevision second = await AddRevisionAsync(laboratory.Id);
        LabRevision third = await AddRevisionAsync(laboratory.Id);

        Assert.Multiple(() =>
        {
            Assert.That(new[] { first.Number, second.Number, third.Number }, Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(new[] { first.LaboratoryId, second.LaboratoryId, third.LaboratoryId },
                Is.All.EqualTo(laboratory.Id));
            Assert.That(new[] { first.Id, second.Id, third.Id }, Is.Unique);
        });
    }

    // Srz LAB-01: ID ostaje isti kroz revizije i izmene naslova.
    [Test]
    public async Task RevisionsAndRename_KeepTheSameLaboratoryId()
    {
        Laboratory laboratory = await AddLaboratoryAsync("Prva verzija");
        await AddRevisionAsync(laboratory.Id);

        Assert.That(laboratory.Rename("Druga verzija").IsSuccess, Is.True);
        RepositoryResult updated = await _repository.UpdateAsync(laboratory);
        await AddRevisionAsync(laboratory.Id);

        ILaboratoryRepository reopened = Reopen();
        Laboratory? stored = await reopened.GetByIdAsync(laboratory.Id);
        IReadOnlyList<LabRevision> revisions = await RevisionsAsync(reopened, laboratory.Id);

        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.Ok));
        Assert.That(stored, Is.Not.Null);
        Assert.Multiple(() =>
        {
            Assert.That(stored!.Id, Is.EqualTo(laboratory.Id));
            Assert.That(stored.Title, Is.EqualTo("Druga verzija"));
            Assert.That(revisions.Select(r => r.Number), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(revisions.Select(r => r.LaboratoryId), Is.All.EqualTo(laboratory.Id));
        });
    }

    [Test]
    public async Task GetRevisions_ForNewLaboratory_ReturnsEmptyList()
    {
        Laboratory laboratory = await AddLaboratoryAsync();

        IReadOnlyList<LabRevision> revisions = await RevisionsAsync(Reopen(), laboratory.Id);

        Assert.That(revisions, Is.Empty);
    }

    [Test]
    public async Task GetRevisions_ReturnsOnlyRevisionsOfThatLaboratory()
    {
        Laboratory first = await AddLaboratoryAsync("Prva");
        Laboratory second = await AddLaboratoryAsync("Druga");
        await AddRevisionAsync(first.Id);
        await AddRevisionAsync(second.Id);
        await AddRevisionAsync(first.Id);

        ILaboratoryRepository reopened = Reopen();
        IReadOnlyList<LabRevision> firstRevisions = await RevisionsAsync(reopened, first.Id);
        IReadOnlyList<LabRevision> secondRevisions = await RevisionsAsync(reopened, second.Id);

        Assert.Multiple(() =>
        {
            Assert.That(firstRevisions.Select(r => r.Number), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(firstRevisions.Select(r => r.LaboratoryId), Is.All.EqualTo(first.Id));
            Assert.That(secondRevisions.Select(r => r.Number), Is.EqualTo(new[] { 1 }));
            Assert.That(secondRevisions.Select(r => r.LaboratoryId), Is.All.EqualTo(second.Id));
        });
    }

    [Test]
    public async Task List_ContainsAddedLaboratories()
    {
        Laboratory first = await AddLaboratoryAsync("Prva");
        Laboratory second = await AddLaboratoryAsync("Druga");

        IReadOnlyList<Laboratory> all = await Reopen().ListAsync();

        Assert.That(all.Select(l => l.Id), Is.SupersetOf(new[] { first.Id, second.Id }));
    }

    [Test]
    public async Task GetById_ForMissingLaboratory_ReturnsNull()
    {
        Laboratory? stored = await _repository.GetByIdAsync(Guid.NewGuid());

        Assert.That(stored, Is.Null);
    }

    // Dupli ID stize iz drugog zahteva, zato ide kroz novi pristup skladistu.
    [Test]
    public async Task Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal()
    {
        Laboratory original = await AddLaboratoryAsync("Original");
        Laboratory copy = RequireLaboratory(Laboratory.Rehydrate(
            original.Id, _courseId, "Kopija", LabStatus.Draft, _teacherId, original.CreatedAt));

        RepositoryResult added = await Reopen().AddAsync(copy);

        Laboratory? stored = await Reopen().GetByIdAsync(original.Id);
        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.DuplicateId));
        Assert.That(stored?.Title, Is.EqualTo("Original"));
    }

    [Test]
    public async Task Add_WithNull_ReturnsInvalidInput()
    {
        RepositoryResult added = await _repository.AddAsync(null!);

        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.InvalidInput));
    }

    [Test]
    public async Task Update_ForMissingLaboratory_ReturnsNotFoundAndDoesNotCreateIt()
    {
        Laboratory neverAdded = NewLaboratory();

        RepositoryResult updated = await _repository.UpdateAsync(neverAdded);

        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.NotFound));
        Assert.That(await Reopen().GetByIdAsync(neverAdded.Id), Is.Null);
    }

    [Test]
    public async Task Update_WithNull_ReturnsInvalidInput()
    {
        RepositoryResult updated = await _repository.UpdateAsync(null!);

        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.InvalidInput));
    }

    [Test]
    public async Task AddRevision_ForMissingLaboratory_ReturnsNotFound()
    {
        RepositoryResult<LabRevision> added = await _repository.AddRevisionAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(added.Status, Is.EqualTo(RepositoryStatus.NotFound));
            Assert.That(added.Value, Is.Null);
        });
    }

    [Test]
    public async Task GetRevisions_ForMissingLaboratory_ReturnsNotFound()
    {
        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await _repository.GetRevisionsAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(revisions.Status, Is.EqualTo(RepositoryStatus.NotFound));
            Assert.That(revisions.Value, Is.Null);
        });
    }
}
