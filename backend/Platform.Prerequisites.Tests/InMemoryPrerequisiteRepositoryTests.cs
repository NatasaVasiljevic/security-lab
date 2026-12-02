using NUnit.Framework;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class InMemoryPrerequisiteRepositoryTests
{
    private readonly Guid _labA = Guid.NewGuid();
    private readonly Guid _labB = Guid.NewGuid();

    [Test]
    public async Task AddAsync_NewPrerequisite_IsSaved()
    {
        var repository = new InMemoryPrerequisiteRepository();
        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var result = await repository.AddAsync(prerequisite);
        var saved = await repository.GetForLaboratoryAsync(_labA);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo(AddPrerequisiteResult.Added));
            Assert.That(saved.IsSuccess, Is.True);
            Assert.That(saved.Value, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task AddAsync_Duplicate_IsRejected()
    {
        var repository = new InMemoryPrerequisiteRepository();
        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var initial = await repository.AddAsync(prerequisite);
        Assert.That(initial.IsSuccess, Is.True);
        Assert.That(initial.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var result = await repository.AddAsync(prerequisite);
        var saved = await repository.GetForLaboratoryAsync(_labA);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo(AddPrerequisiteResult.Duplicate));
            Assert.That(saved.IsSuccess, Is.True);
            Assert.That(saved.Value, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task AddAsync_Cycle_IsRejected()
    {
        var repository = new InMemoryPrerequisiteRepository();

        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;
        var reversePrerequisite = LabPrerequisite.Create(_labB, _labA).Value!;

        var initial = await repository.AddAsync(prerequisite);
        Assert.That(initial.IsSuccess, Is.True);
        Assert.That(initial.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var result = await repository.AddAsync(reversePrerequisite);
        var saved = await repository.GetForLaboratoryAsync(_labB);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Value, Is.EqualTo(AddPrerequisiteResult.WouldCreateCycle));
            Assert.That(saved.IsSuccess, Is.True);
            Assert.That(saved.Value, Is.Empty);
        });
    }

    [Test]
    public async Task RemoveAsync_ExistingPrerequisite_ReturnsTrue()
    {
        var repository = new InMemoryPrerequisiteRepository();
        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var initial = await repository.AddAsync(prerequisite);
        Assert.That(initial.IsSuccess, Is.True);
        Assert.That(initial.Value, Is.EqualTo(AddPrerequisiteResult.Added));

        var removed = await repository.RemoveAsync(prerequisite);
        var saved = await repository.GetForLaboratoryAsync(_labA);

        Assert.Multiple(() =>
        {
            Assert.That(removed.IsSuccess, Is.True);
            Assert.That(removed.Value, Is.True);
            Assert.That(saved.IsSuccess, Is.True);
            Assert.That(saved.Value, Is.Empty);
        });
    }

    [Test]
    public async Task RemoveAsync_MissingPrerequisite_ReturnsFalse()
    {
        var repository = new InMemoryPrerequisiteRepository();
        var prerequisite = LabPrerequisite.Create(_labA, _labB).Value!;

        var removed = await repository.RemoveAsync(prerequisite);

        Assert.Multiple(() =>
        {
            Assert.That(removed.IsSuccess, Is.True);
            Assert.That(removed.Value, Is.False);
        });
    }
}