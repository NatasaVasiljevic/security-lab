using Platform.Api.Modules.Laboratories.Domain;

namespace Laboratories.Tests;

public class LaboratoryTests
{
    private static readonly Guid CreatorId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly DateTimeOffset CreatedAt = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    private static Laboratory RequireLaboratory(LaboratoryResult result)
    {
        Assert.That(result.IsSuccess, Is.True, $"Unexpected domain failure: {result.Error}");
        Assert.That(result.Error, Is.Null);
        return result.Laboratory!;
    }

    private static void AssertFailure(LaboratoryResult result, LaboratoryError expected)
    {
        Assert.That(result.IsSuccess, Is.False);
        Assert.That(result.Error, Is.EqualTo(expected));
        Assert.That(result.Laboratory, Is.Null);
    }

    [Test]
    public void Create_AssignsServerIdentityCourseCreatorStatusAndUtcTime()
    {
        var clock = new FixedTimeProvider(CreatedAt.ToOffset(TimeSpan.FromHours(2)));
        var lab = RequireLaboratory(Laboratory.Create(CourseId, "  Title  ", CreatorId, clock));
        var other = RequireLaboratory(Laboratory.Create(CourseId, "Title", CreatorId, clock));
        Assert.That(lab.Id, Is.Not.EqualTo(Guid.Empty));
        Assert.That(other.Id, Is.Not.EqualTo(lab.Id));
        Assert.That(lab.CourseId, Is.EqualTo(CourseId));
        Assert.That(lab.CreatedBy, Is.EqualTo(CreatorId));
        Assert.That(lab.Status, Is.EqualTo(LabStatus.Draft));
        Assert.That(lab.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(lab.CreatedAt.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(lab.Title, Is.EqualTo("Title"));
    }

    [Test]
    public void Create_UsesSystemClockByDefault()
    {
        var before = DateTimeOffset.UtcNow;
        var lab = RequireLaboratory(Laboratory.Create(CourseId, "Title", CreatorId));
        Assert.That(lab.CreatedAt, Is.InRange(before, DateTimeOffset.UtcNow));
    }

    [Test]
    public void Create_WithEmptyCourse_ReturnsFailure() =>
        AssertFailure(Laboratory.Create(Guid.Empty, "Title", CreatorId), LaboratoryError.EmptyCourseId);

    [Test]
    public void Create_WithEmptyCreator_ReturnsFailure() =>
        AssertFailure(Laboratory.Create(CourseId, "Title", Guid.Empty), LaboratoryError.EmptyCreatorId);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Create_WithMissingTitle_ReturnsFailure(string? title) =>
        AssertFailure(Laboratory.Create(CourseId, title, CreatorId), LaboratoryError.EmptyTitle);

    [Test]
    public void Create_WithOverlongTitle_ReturnsFailure() =>
        AssertFailure(Laboratory.Create(CourseId, new string('a', Laboratory.MaxTitleLength + 1), CreatorId), LaboratoryError.TitleTooLong);

    [Test]
    public void Rehydrate_PreservesStoredDataAndNormalizesTime()
    {
        var id = Guid.NewGuid();
        var lab = RequireLaboratory(Laboratory.Rehydrate(id, CourseId, "Title", LabStatus.Archived, CreatorId,
            CreatedAt.ToOffset(TimeSpan.FromHours(2))));
        Assert.That(lab.Id, Is.EqualTo(id));
        Assert.That(lab.CourseId, Is.EqualTo(CourseId));
        Assert.That(lab.Status, Is.EqualTo(LabStatus.Archived));
        Assert.That(lab.CreatedBy, Is.EqualTo(CreatorId));
        Assert.That(lab.CreatedAt, Is.EqualTo(CreatedAt));
        Assert.That(lab.CreatedAt.Offset, Is.EqualTo(TimeSpan.Zero));
    }

    [Test]
    public void Rehydrate_LegacyRowHasNoCourse()
    {
        var lab = RequireLaboratory(Laboratory.Rehydrate(Guid.NewGuid(), "Title", LabStatus.Draft, CreatorId, CreatedAt));
        Assert.That(lab.CourseId, Is.EqualTo(Guid.Empty));
    }

    [Test]
    public void Rehydrate_WithEmptyCourse_ReturnsFailure() =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), Guid.Empty, "Title", LabStatus.Draft, CreatorId, CreatedAt), LaboratoryError.EmptyCourseId);

    [Test]
    public void Rehydrate_WithEmptyId_ReturnsFailure() =>
        AssertFailure(Laboratory.Rehydrate(Guid.Empty, CourseId, "Title", LabStatus.Draft, CreatorId, CreatedAt), LaboratoryError.EmptyId);

    [Test]
    public void Rehydrate_WithEmptyCreator_ReturnsFailure() =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), CourseId, "Title", LabStatus.Draft, Guid.Empty, CreatedAt), LaboratoryError.EmptyCreatorId);

    [TestCase(-1)]
    [TestCase(99)]
    public void Rehydrate_WithUndefinedStatus_ReturnsFailure(int status) =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), CourseId, "Title", (LabStatus)status, CreatorId, CreatedAt), LaboratoryError.InvalidStatus);

    [Test]
    public void Rehydrate_WithMissingTime_ReturnsFailure() =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), CourseId, "Title", LabStatus.Draft, CreatorId, default), LaboratoryError.MissingCreationTime);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Rehydrate_WithMissingTitle_ReturnsFailure(string? title) =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), CourseId, title, LabStatus.Draft, CreatorId, CreatedAt), LaboratoryError.EmptyTitle);

    [Test]
    public void Rehydrate_WithOverlongTitle_ReturnsFailure() =>
        AssertFailure(Laboratory.Rehydrate(Guid.NewGuid(), CourseId, new string('a', 201), LabStatus.Draft, CreatorId, CreatedAt), LaboratoryError.TitleTooLong);

    [TestCase(LabStatus.Draft)]
    [TestCase(LabStatus.Archived)]
    public void Rename_PreservesAllPermanentData(LabStatus status)
    {
        var id = Guid.NewGuid();
        var lab = RequireLaboratory(Laboratory.Rehydrate(id, CourseId, "Original", status, CreatorId, CreatedAt));
        var renamed = RequireLaboratory(lab.Rename("  Updated  "));
        Assert.That(renamed, Is.SameAs(lab));
        Assert.That(lab.Title, Is.EqualTo("Updated"));
        AssertPermanentData(lab, id, status);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("overlong")]
    public void Rename_InvalidTitle_ReturnsFailureAndPreservesAllState(string? title)
    {
        var id = Guid.NewGuid();
        var lab = RequireLaboratory(Laboratory.Rehydrate(id, CourseId, "Original", LabStatus.Draft, CreatorId, CreatedAt));
        bool overlong = title == "overlong";
        AssertFailure(lab.Rename(overlong ? new string('a', 201) : title),
            overlong ? LaboratoryError.TitleTooLong : LaboratoryError.EmptyTitle);
        Assert.That(lab.Title, Is.EqualTo("Original"));
        AssertPermanentData(lab, id, LabStatus.Draft);
    }

    [Test]
    public void MaximumLengthTitle_IsAcceptedByCreateRestoreAndRename()
    {
        string title = new string('a', Laboratory.MaxTitleLength);
        var lab = RequireLaboratory(Laboratory.Create(CourseId, " " + title + " ", CreatorId));
        var restored = RequireLaboratory(Laboratory.Rehydrate(lab.Id, CourseId, title, lab.Status, lab.CreatedBy, lab.CreatedAt));
        RequireLaboratory(lab.Rename(title));
        Assert.That(lab.Title, Is.EqualTo(title));
        Assert.That(restored.Title, Is.EqualTo(title));
    }

    private static void AssertPermanentData(Laboratory lab, Guid id, LabStatus status)
    {
        Assert.That(lab.Id, Is.EqualTo(id));
        Assert.That(lab.CourseId, Is.EqualTo(CourseId));
        Assert.That(lab.Status, Is.EqualTo(status));
        Assert.That(lab.CreatedBy, Is.EqualTo(CreatorId));
        Assert.That(lab.CreatedAt, Is.EqualTo(CreatedAt));
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
