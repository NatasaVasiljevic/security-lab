using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LaboratoryRepositoryTests
{
    private static readonly Guid TeacherId = Guid.NewGuid();
    private static readonly Guid CourseId = Guid.NewGuid();

    private InMemoryLaboratoryRepository _repository = null!;

    [SetUp]
    public void SetUp()
    {
        _repository = new InMemoryLaboratoryRepository();
    }

    private async Task<Laboratory> AddLabAsync(string title = "SQL injection")
    {
        var lab = Laboratory.Create(CourseId, title, TeacherId).Laboratory!;
        RepositoryResult added = await _repository.AddAsync(lab);
        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.Ok));
        return lab;
    }

    private async Task<LabRevision> AddRevisionAsync(Guid laboratoryId)
    {
        RepositoryResult<LabRevision> added = await _repository.AddRevisionAsync(laboratoryId);
        Assert.That(added.IsSuccess, Is.True);
        return added.Value!;
    }

    [Test]
    public async Task Add_ThenGetById_ReturnsSameLaboratory()
    {
        Laboratory lab = await AddLabAsync();

        Laboratory? stored = await _repository.GetByIdAsync(lab.Id);

        Assert.That(stored, Is.Not.Null);
        Assert.That(stored!.Id, Is.EqualTo(lab.Id));
        Assert.That(stored.CourseId, Is.EqualTo(CourseId));
        Assert.That(stored.Title, Is.EqualTo("SQL injection"));
        Assert.That(stored.Status, Is.EqualTo(LabStatus.Draft));
        Assert.That(stored.CreatedBy, Is.EqualTo(TeacherId));
        Assert.That(stored.CreatedAt, Is.EqualTo(lab.CreatedAt));
    }

    [Test]
    public async Task Add_WithNull_ReturnsInvalidInput()
    {
        RepositoryResult result = await _repository.AddAsync(null!);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.InvalidInput));
        Assert.That(await _repository.ListAsync(), Is.Empty);
    }

    [Test]
    public async Task ChangeWithoutUpdate_IsNotStored()
    {
        Laboratory lab = await AddLabAsync("Original");

        lab.Rename("Nesacuvana izmena");

        Laboratory? stored = await _repository.GetByIdAsync(lab.Id);
        Assert.That(stored!.Title, Is.EqualTo("Original"));
    }

    [Test]
    public async Task GetById_WhenLaboratoryDoesNotExist_ReturnsNull()
    {
        Laboratory? stored = await _repository.GetByIdAsync(Guid.NewGuid());

        Assert.That(stored, Is.Null);
    }

    [Test]
    public async Task List_ReturnsAllStoredLaboratories()
    {
        Laboratory first = await AddLabAsync("SQL injection");
        Laboratory second = await AddLabAsync("XSS");

        IReadOnlyList<Laboratory> all = await _repository.ListAsync();

        Assert.That(all.Select(l => l.Id), Is.EquivalentTo(new[] { first.Id, second.Id }));
    }

    [Test]
    public async Task Add_WithExistingId_ReturnsDuplicateIdAndKeepsOriginal()
    {
        Laboratory original = await AddLabAsync("Original");
        Laboratory sameId = Laboratory.Rehydrate(
            original.Id, CourseId, "Pokusaj prepisivanja", LabStatus.Draft, Guid.NewGuid(), DateTimeOffset.UtcNow).Laboratory!;

        RepositoryResult result = await _repository.AddAsync(sameId);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.DuplicateId));
        Laboratory? stored = await _repository.GetByIdAsync(original.Id);
        Assert.That(stored!.Title, Is.EqualTo("Original"));
        Assert.That(stored.CreatedBy, Is.EqualTo(TeacherId));
    }

    [Test]
    public async Task AfterTwoRevisions_LaboratoryIdIsUnchanged()
    {
        Laboratory lab = await AddLabAsync();
        Guid originalId = lab.Id;

        LabRevision first = await AddRevisionAsync(originalId);
        LabRevision second = await AddRevisionAsync(originalId);

        Laboratory? stored = await _repository.GetByIdAsync(originalId);
        Assert.That(stored!.Id, Is.EqualTo(originalId));
        Assert.That(first.LaboratoryId, Is.EqualTo(originalId));
        Assert.That(second.LaboratoryId, Is.EqualTo(originalId));
        Assert.That(second.Id, Is.Not.EqualTo(first.Id));
    }

    [Test]
    public async Task RevisionNumbers_GrowOneTwoThree()
    {
        Laboratory lab = await AddLabAsync();

        await AddRevisionAsync(lab.Id);
        await AddRevisionAsync(lab.Id);
        await AddRevisionAsync(lab.Id);

        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await _repository.GetRevisionsAsync(lab.Id);
        Assert.That(revisions.IsSuccess, Is.True);
        Assert.That(revisions.Value!.Select(r => r.Number), Is.EqualTo(new[] { 1, 2, 3 }));
    }

    [Test]
    public async Task RevisionNumbers_AreCountedPerLaboratory()
    {
        Laboratory first = await AddLabAsync("SQL injection");
        Laboratory second = await AddLabAsync("XSS");

        await AddRevisionAsync(first.Id);
        await AddRevisionAsync(first.Id);
        LabRevision otherLab = await AddRevisionAsync(second.Id);

        Assert.That(otherLab.Number, Is.EqualTo(1));
    }

    [Test]
    public async Task AddRevision_ForNonExistingLaboratory_ReturnsNotFound()
    {
        Guid unknownId = Guid.NewGuid();

        RepositoryResult<LabRevision> result = await _repository.AddRevisionAsync(unknownId);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.NotFound));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public async Task GetRevisions_ForNonExistingLaboratory_ReturnsNotFound()
    {
        RepositoryResult<IReadOnlyList<LabRevision>> result = await _repository.GetRevisionsAsync(Guid.NewGuid());

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.NotFound));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public async Task NewLaboratory_HasNoRevisions()
    {
        Laboratory lab = await AddLabAsync();

        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await _repository.GetRevisionsAsync(lab.Id);

        Assert.That(revisions.Status, Is.EqualTo(RepositoryStatus.Ok));
        Assert.That(revisions.Value, Is.Empty);
    }

    [Test]
    public async Task RenameAndUpdate_KeepsIdAndRevisions()
    {
        Laboratory lab = await AddLabAsync();
        await AddRevisionAsync(lab.Id);

        lab.Rename("SQL injection - napredno");
        RepositoryResult updated = await _repository.UpdateAsync(lab);

        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.Ok));
        Laboratory? stored = await _repository.GetByIdAsync(lab.Id);
        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await _repository.GetRevisionsAsync(lab.Id);
        Assert.That(stored!.Id, Is.EqualTo(lab.Id));
        Assert.That(stored.Title, Is.EqualTo("SQL injection - napredno"));
        Assert.That(stored.CourseId, Is.EqualTo(CourseId));
        Assert.That(stored.CreatedBy, Is.EqualTo(TeacherId));
        Assert.That(stored.CreatedAt, Is.EqualTo(lab.CreatedAt));
        Assert.That(revisions.Value, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task Update_ForNonExistingLaboratory_ReturnsNotFound()
    {
        var unknown = Laboratory.Create(CourseId, "Nije sacuvana", TeacherId).Laboratory!;

        RepositoryResult result = await _repository.UpdateAsync(unknown);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.NotFound));
        Assert.That(await _repository.GetByIdAsync(unknown.Id), Is.Null);
    }

    [Test]
    public async Task Update_WithNull_ReturnsInvalidInput()
    {
        RepositoryResult result = await _repository.UpdateAsync(null!);

        Assert.That(result.Status, Is.EqualTo(RepositoryStatus.InvalidInput));
    }

    [Test]
    public async Task ConcurrentRevisions_GetUniqueConsecutiveNumbers()
    {
        Laboratory lab = await AddLabAsync();

        RepositoryResult<LabRevision>[] created = await Task.WhenAll(
            Enumerable.Range(0, 50).Select(_ => Task.Run(() => _repository.AddRevisionAsync(lab.Id))));

        Assert.That(created.All(r => r.IsSuccess), Is.True);
        Assert.That(created.Select(r => r.Value!.Number).OrderBy(n => n), Is.EqualTo(Enumerable.Range(1, 50)));
    }
}
