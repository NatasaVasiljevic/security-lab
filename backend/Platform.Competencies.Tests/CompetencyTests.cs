using NUnit.Framework;
using Platform.Competencies.Domain;

namespace Platform.Competencies.Tests;

[TestFixture]
public sealed class CompetencyTests
{
    [Test]
    public void Catalog_HasStableUniqueIdsAndNames()
    {
        Assert.That(BuiltInCompetencies.All.Select(x => x.Id), Is.EqualTo(new[]
        {
            Guid.Parse("4b677e63-204f-4688-a0eb-a339c343f101"),
            Guid.Parse("4b677e63-204f-4688-a0eb-a339c343f102"),
            Guid.Parse("4b677e63-204f-4688-a0eb-a339c343f103"),
        }));
        Assert.That(BuiltInCompetencies.All.Select(x => x.Name).Distinct().Count(), Is.EqualTo(3));
    }

    [Test]
    public void Competency_KeepsIdentityAndNormalizesOptionalDescription()
    {
        Guid id = Guid.NewGuid();
        var created = Competency.Create(id, "  Analiza logova  ", "  Opis  ");
        Assert.That(created.Status, Is.EqualTo(CompetencyResultStatus.Ok));
        var competency = created.Value!;
        Assert.That(competency.Id, Is.EqualTo(id));
        Assert.That(competency.Name, Is.EqualTo("Analiza logova"));
        Assert.That(competency.Description, Is.EqualTo("Opis"));
        Assert.That(Competency.Create(id, "Name", "  ").Value!.Description, Is.Null);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void Competency_RejectsMissingName(string? name) =>
        Assert.That(Competency.Create(Guid.NewGuid(), name).Status, Is.EqualTo(CompetencyResultStatus.InvalidName));

    [Test]
    public void Competency_RejectsEmptyIdOrOverlongFields()
    {
        Assert.That(Competency.Create(Guid.Empty, "Name").Status, Is.EqualTo(CompetencyResultStatus.InvalidCompetencyId));
        Assert.That(Competency.Create(Guid.NewGuid(), new string('n', Competency.MaxNameLength + 1)).Status,
            Is.EqualTo(CompetencyResultStatus.InvalidName));
        Assert.That(Competency.Create(Guid.NewGuid(), "Name", new string('d', Competency.MaxDescriptionLength + 1)).Status,
            Is.EqualTo(CompetencyResultStatus.InvalidDescription));
    }

    [Test]
    public void Link_ReferencesStableLaboratoryAndCompetencyIds()
    {
        Guid laboratoryId = Guid.NewGuid();
        var created = LaboratoryCompetency.Create(laboratoryId, BuiltInCompetencies.AccessControlId);
        Assert.That(created.Status, Is.EqualTo(CompetencyResultStatus.Ok));
        var link = created.Value!;
        Assert.That(link.LaboratoryId, Is.EqualTo(laboratoryId));
        Assert.That(link.CompetencyId, Is.EqualTo(BuiltInCompetencies.AccessControlId));
        Assert.That(LaboratoryCompetency.Create(Guid.Empty, link.CompetencyId).Status,
            Is.EqualTo(CompetencyResultStatus.InvalidLaboratoryId));
        Assert.That(LaboratoryCompetency.Create(laboratoryId, Guid.Empty).Status,
            Is.EqualTo(CompetencyResultStatus.InvalidCompetencyId));
    }
}
