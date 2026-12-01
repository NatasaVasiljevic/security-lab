using NUnit.Framework;
using Platform.Prerequisites.Domain;

namespace Platform.Prerequisites.Tests;

[TestFixture]
public class PrerequisiteRulesTests
{
    [Test]
    public void IsDuplicate_SamePairExists_ReturnsTrue()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!
        };

        bool result = PrerequisiteRules.IsDuplicate(
            existing,
            LabPrerequisite.Create(labA, labB).Value!);

        Assert.That(result, Is.True);
    }

    [Test]
    public void IsDuplicate_DifferentPair_ReturnsFalse()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();
        Guid labC = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!
        };

        bool result = PrerequisiteRules.IsDuplicate(
            existing,
            LabPrerequisite.Create(labA, labC).Value!);

        Assert.That(result, Is.False);
    }

    [Test]
    public void WouldCreateCycle_TwoLaboratories_ReturnsTrue()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!
        };

        bool result = PrerequisiteRules.WouldCreateCycle(
            existing,
            LabPrerequisite.Create(labB, labA).Value!);

        Assert.That(result, Is.True);
    }

    [Test]
    public void WouldCreateCycle_ThreeLaboratories_ReturnsTrue()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();
        Guid labC = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!,
            LabPrerequisite.Create(labB, labC).Value!
        };

        bool result = PrerequisiteRules.WouldCreateCycle(
            existing,
            LabPrerequisite.Create(labC, labA).Value!);

        Assert.That(result, Is.True);
    }

    [Test]
    public void WouldCreateCycle_NormalChain_ReturnsFalse()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();
        Guid labC = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!
        };

        bool result = PrerequisiteRules.WouldCreateCycle(
            existing,
            LabPrerequisite.Create(labB, labC).Value!);

        Assert.That(result, Is.False);
    }

    [Test]
    public void WouldCreateCycle_SharedPrerequisite_ReturnsFalse()
    {
        Guid labA = Guid.NewGuid();
        Guid labB = Guid.NewGuid();
        Guid labC = Guid.NewGuid();
        Guid labD = Guid.NewGuid();

        var existing = new[]
        {
            LabPrerequisite.Create(labA, labB).Value!,
            LabPrerequisite.Create(labA, labC).Value!,
            LabPrerequisite.Create(labB, labD).Value!
        };

        bool result = PrerequisiteRules.WouldCreateCycle(
            existing,
            LabPrerequisite.Create(labC, labD).Value!);

        Assert.That(result, Is.False);
    }
}