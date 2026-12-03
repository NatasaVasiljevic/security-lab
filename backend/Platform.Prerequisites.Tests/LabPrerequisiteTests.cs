using NUnit.Framework;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class LabPrerequisiteTests
{
    [Test]
    public void Create_ValidLaboratories_SavesBothIds()
    {
        Guid laboratoryId = Guid.NewGuid();
        Guid requiredId = Guid.NewGuid();

        var result = LabPrerequisite.Create(laboratoryId, requiredId);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Value, Is.Not.Null);

        var prerequisite = result.Value!;

        Assert.Multiple(() =>
        {
            Assert.That(prerequisite.LaboratoryId, Is.EqualTo(laboratoryId));
            Assert.That(prerequisite.RequiredLaboratoryId, Is.EqualTo(requiredId));
            Assert.That(result.Error, Is.Null);
        });
    }

    [Test]
    public void Create_SameLaboratory_IsRejected()
    {
        Guid laboratoryId = Guid.NewGuid();

        var result = LabPrerequisite.Create(laboratoryId, laboratoryId);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
        });
    }

    [Test]
    public void Create_EmptyLaboratoryId_IsRejected()
    {
        var result = LabPrerequisite.Create(Guid.Empty, Guid.NewGuid());

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
        });
    }

    [Test]
    public void Create_EmptyRequiredLaboratoryId_IsRejected()
    {
        var result = LabPrerequisite.Create(Guid.NewGuid(), Guid.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error,
                Is.EqualTo(PrerequisiteRepositoryError.InvalidPrerequisite));
        });
    }
}