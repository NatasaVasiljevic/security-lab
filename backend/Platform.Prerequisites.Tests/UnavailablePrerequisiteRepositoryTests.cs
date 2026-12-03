using NUnit.Framework;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class UnavailablePrerequisiteRepositoryTests
{
    private readonly UnavailablePrerequisiteRepository _repository = new();

    [Test]
    public async Task AddAsync_WhenPersistenceIsUnavailable_ReturnsFailure()
    {
        var prerequisite = LabPrerequisite.Create(
            Guid.NewGuid(), Guid.NewGuid()).Value!;

        var result = await _repository.AddAsync(prerequisite);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }

    [Test]
    public async Task RemoveAsync_WhenPersistenceIsUnavailable_ReturnsFailure()
    {
        var prerequisite = LabPrerequisite.Create(
            Guid.NewGuid(), Guid.NewGuid()).Value!;

        var result = await _repository.RemoveAsync(prerequisite);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }

    [Test]
    public async Task GetForLaboratoryAsync_WhenPersistenceIsUnavailable_ReturnsFailure()
    {
        var result = await _repository.GetForLaboratoryAsync(Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.StorageUnavailable));
        });
    }
}