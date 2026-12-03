using Platform.Api.Modules.Laboratories.Application;
using Platform.Api.Modules.Laboratories.Domain;
using Platform.Api.Modules.Laboratories.Infrastructure;

namespace Laboratories.Tests;

// Skladiste bez baze (van Development okruzenja): nista ne cita ni ne upisuje i ne baca izuzetke.
[TestFixture]
public sealed class UnavailableLaboratoryRepositoryTests
{
    private readonly UnavailableLaboratoryRepository _repository = new();

    private static Laboratory NewLaboratory() => Laboratory.Create(Guid.NewGuid(), "SQL injection", Guid.NewGuid()).Laboratory!;

    [Test]
    public async Task Add_ReturnsUnavailable()
    {
        RepositoryResult added = await _repository.AddAsync(NewLaboratory());

        Assert.That(added.Status, Is.EqualTo(RepositoryStatus.Unavailable));
    }

    [Test]
    public async Task Update_ReturnsUnavailable()
    {
        RepositoryResult updated = await _repository.UpdateAsync(NewLaboratory());

        Assert.That(updated.Status, Is.EqualTo(RepositoryStatus.Unavailable));
    }

    [Test]
    public async Task AddRevision_ReturnsUnavailableWithoutRevision()
    {
        RepositoryResult<LabRevision> added = await _repository.AddRevisionAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(added.Status, Is.EqualTo(RepositoryStatus.Unavailable));
            Assert.That(added.Value, Is.Null);
        });
    }

    [Test]
    public async Task GetRevisions_ReturnsUnavailableWithoutList()
    {
        RepositoryResult<IReadOnlyList<LabRevision>> revisions = await _repository.GetRevisionsAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(revisions.Status, Is.EqualTo(RepositoryStatus.Unavailable));
            Assert.That(revisions.Value, Is.Null);
        });
    }

    [Test]
    public async Task Reads_FindNothing()
    {
        Laboratory? stored = await _repository.GetByIdAsync(Guid.NewGuid());
        IReadOnlyList<Laboratory> all = await _repository.ListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stored, Is.Null);
            Assert.That(all, Is.Empty);
        });
    }
}
