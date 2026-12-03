using Team21.Acc.Core.Common;
using Team21.Acc.Core.Courses;
using Team21.Acc.Tests.Support;

namespace Team21.Acc.Tests.Courses;

public class CourseTests
{
    [Test]
    public void NewCourseHasStableIdentityAndAllowsEnrollment()
    {
        var actor = Guid.NewGuid();
        var course = CourseFixture.Create(" oib-2026 ", "  OIB  ", "  Vežbe  ", actor);

        Assert.Multiple(() =>
        {
            Assert.That(course.Id, Is.Not.EqualTo(Guid.Empty));
            Assert.That(course.Code, Is.EqualTo("OIB-2026"));
            Assert.That(course.Name, Is.EqualTo("OIB"));
            Assert.That(course.Description, Is.EqualTo("Vežbe"));
            Assert.That(course.CreatedBy, Is.EqualTo(actor));
            Assert.That(course.Status, Is.EqualTo(CourseStatus.Active));
            Assert.That(course.CanEnroll, Is.True);
            Assert.That(course.ArchivedAt, Is.Null);
            Assert.That(course.ArchivedBy, Is.Null);
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" \t\n")]
    public void EmptyNameIsRejected(string? name) =>
        Assert.That(Course.Create("OIB", name, null, Guid.NewGuid()).Error,
            Is.EqualTo(Error.Validation("Course name is required.")));

    [TestCase(null)]
    [TestCase("")]
    [TestCase(" \t\n")]
    public void EmptyCodeIsRejected(string? code) =>
        Assert.That(Course.Create(code, "OIB", null, Guid.NewGuid()).Error,
            Is.EqualTo(Error.Validation("Course code is required.")));

    [Test]
    public void LengthLimitsAreEnforced()
    {
        Assert.That(Course.Create(new string('C', Course.MaxCodeLength), new string('n', Course.MaxNameLength),
            new string('d', Course.MaxDescriptionLength), Guid.NewGuid()).IsSuccess, Is.True);
        Assert.That(Course.Create("OIB", new string('n', Course.MaxNameLength + 1), null, Guid.NewGuid()).Error,
            Is.EqualTo(Error.Validation("Course name is too long.")));
        Assert.That(Course.Create("OIB", "OIB", new string('d', Course.MaxDescriptionLength + 1), Guid.NewGuid()).Error,
            Is.EqualTo(Error.Validation("Course description is too long.")));
        Assert.That(Course.Create(new string('C', Course.MaxCodeLength + 1), "OIB", null, Guid.NewGuid()).Error,
            Is.EqualTo(Error.Validation("Course code is too long.")));
    }

    [Test]
    public void CodeLengthIsCheckedBeforeNameInDomain()
    {
        var result = Course.Create(new string('C', Course.MaxCodeLength + 1), "", null, Guid.NewGuid());

        Assert.That(result.Error, Is.EqualTo(Error.Validation("Course code is too long.")));
        Assert.That(result.Value, Is.Null);
    }

    [Test]
    public void DescriptionIsOptional() =>
        Assert.That(CourseFixture.Create("OIB", "OIB", null, Guid.NewGuid()).Description, Is.Empty);

    [Test]
    public void CreatorAndArchiveActorAreRequired()
    {
        Assert.That(Course.Create("OIB", "OIB", null, Guid.Empty).Error,
            Is.EqualTo(Error.Validation("A course creator is required.")));
        var course = CourseFixture.Create("OIB", "OIB", null, Guid.NewGuid());
        Assert.That(course.Archive(Guid.Empty).Error, Is.EqualTo(Error.Validation("An archive actor is required.")));
        Assert.That(course.CanEnroll, Is.True);
    }

    [Test]
    public void ArchiveDisallowsNewEnrollmentAndPreservesCourseData()
    {
        var course = CourseFixture.Create("OIB", "OIB", "Istorija", Guid.NewGuid());
        var original = (course.Id, course.Code, course.Name, course.Description, course.CreatedBy, course.CreatedAt);
        var actor = Guid.NewGuid();
        var before = DateTime.UtcNow;

        Assert.That(course.Archive(actor).IsSuccess, Is.True);

        Assert.Multiple(() =>
        {
            Assert.That(course.Status, Is.EqualTo(CourseStatus.Archived));
            Assert.That(course.CanEnroll, Is.False);
            Assert.That(course.IsDeleted, Is.False);
            Assert.That(course.DeletedAt, Is.Null);
            Assert.That(course.DeletedBy, Is.Null);
            Assert.That(course.ArchivedAt, Is.GreaterThanOrEqualTo(before));
            Assert.That(course.ArchivedAt!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(course.ArchivedBy, Is.EqualTo(actor));
            Assert.That(course.UpdatedBy, Is.EqualTo(actor));
            Assert.That((course.Id, course.Code, course.Name, course.Description, course.CreatedBy, course.CreatedAt),
                Is.EqualTo(original));
        });
    }

    [Test]
    public void RepeatedArchiveKeepsOriginalActorAndTime()
    {
        var course = CourseFixture.Create("OIB", "OIB", null, Guid.NewGuid());
        Assert.That(course.Archive(Guid.NewGuid()).IsSuccess, Is.True);
        var original = (course.ArchivedAt, course.ArchivedBy, course.UpdatedBy);

        Assert.That(course.Archive(Guid.NewGuid()).IsSuccess, Is.True);

        Assert.That((course.ArchivedAt, course.ArchivedBy, course.UpdatedBy), Is.EqualTo(original));
    }

    [Test]
    public void SoftDeletedCourseDoesNotAllowEnrollmentOrArchiving()
    {
        var course = CourseFixture.Create("OIB", "OIB", null, Guid.NewGuid());
        course.IsDeleted = true;
        Assert.That(course.CanEnroll, Is.False);
        Assert.That(course.Archive(Guid.NewGuid()).Error, Is.EqualTo(Error.NotFound("Course not found.")));
        Assert.That(course.Status, Is.EqualTo(CourseStatus.Active));
        Assert.That(course.ArchivedAt, Is.Null);
    }
}
