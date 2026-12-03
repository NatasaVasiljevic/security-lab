using Platform.Api.Modules.Laboratories.Domain;

namespace Laboratories.Tests;

[TestFixture]
public sealed class LabRevisionTests
{
    [Test]
    public void Create_KeepsLaboratoryIdAndNumber()
    {
        Guid laboratoryId = Guid.NewGuid();

        LabRevisionResult result = LabRevision.Create(laboratoryId, 1);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Error, Is.Null);
        Assert.That(result.Revision!.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(result.Revision.LaboratoryId, Is.EqualTo(laboratoryId));
        Assert.That(result.Revision.Number, Is.EqualTo(1));
    }

    [Test]
    public void Create_WithExistingId_KeepsThatId()
    {
        Guid id = Guid.NewGuid();

        LabRevisionResult result = LabRevision.Create(id, Guid.NewGuid(), 3);

        Assert.That(result.IsSuccess, Is.True);
        Assert.That(result.Revision!.Id, Is.EqualTo(id));
        Assert.That(result.Revision.Number, Is.EqualTo(3));
    }

    [Test]
    public void Create_WithEmptyLaboratoryId_IsRejected()
    {
        LabRevisionResult result = LabRevision.Create(Guid.Empty, 1);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Revision, Is.Null);
        Assert.That(result.Error, Is.EqualTo(LabRevisionError.EmptyLaboratoryId));
    }

    [Test]
    public void Create_WithEmptyRevisionId_IsRejected()
    {
        LabRevisionResult result = LabRevision.Create(Guid.Empty, Guid.NewGuid(), 1);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Revision, Is.Null);
        Assert.That(result.Error, Is.EqualTo(LabRevisionError.EmptyId));
    }

    [TestCase(0)]
    [TestCase(-1)]
    public void Create_WithNumberBelowOne_IsRejected(int number)
    {
        LabRevisionResult result = LabRevision.Create(Guid.NewGuid(), number);

        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Revision, Is.Null);
        Assert.That(result.Error, Is.EqualTo(LabRevisionError.NumberBelowOne));
    }
}
