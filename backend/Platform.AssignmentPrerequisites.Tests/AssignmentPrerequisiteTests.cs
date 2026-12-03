using Platform.AssignmentPrerequisites.Domain;
using static Platform.AssignmentPrerequisites.Tests.Support.TestData;

namespace Platform.AssignmentPrerequisites.Tests;

[TestFixture]
public class AssignmentPrerequisiteTests
{
    [Test]
    public void ValidPrerequisite_KeepsAllValues()
    {
        PrerequisiteResult result = AssignmentPrerequisite.Create(
            Course, AssignmentB, AssignmentA, CompletionRequirement.PassedOrPartial, Teacher, Now);

        Assert.That(result.IsSuccess, Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(result.Error, Is.Null);
            Assert.That(result.Value!.CourseId, Is.EqualTo(Course));
            Assert.That(result.Value.AssignmentId, Is.EqualTo(AssignmentB));
            Assert.That(result.Value.RequiredAssignmentId, Is.EqualTo(AssignmentA));
            Assert.That(result.Value.CompletionRequirement, Is.EqualTo(CompletionRequirement.PassedOrPartial));
            Assert.That(result.Value.CreatedById, Is.EqualTo(Teacher));
            Assert.That(result.Value.CreatedAtUtc, Is.EqualTo(Now));
        });
    }

    [Test]
    public void AssignmentCannotRequireItself()
    {
        AssertRejected(
            AssignmentPrerequisite.Create(Course, AssignmentA, AssignmentA, CompletionRequirement.Passed, Teacher, Now),
            PrerequisiteError.SelfReference);
    }

    [Test]
    public void EmptyAssignmentIds_AreRejected()
    {
        AssertRejected(
            AssignmentPrerequisite.Create(Course, Guid.Empty, AssignmentA, CompletionRequirement.Passed, Teacher, Now),
            PrerequisiteError.MissingAssignmentId);
        AssertRejected(
            AssignmentPrerequisite.Create(Course, AssignmentA, Guid.Empty, CompletionRequirement.Passed, Teacher, Now),
            PrerequisiteError.MissingRequiredAssignmentId);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("course oib")]
    [TestCase("course-oib'; DROP TABLE x;--")]
    [TestCase("course-oib\n")]
    public void InvalidCourseId_IsRejected(string? courseId)
    {
        AssertRejected(
            AssignmentPrerequisite.Create(courseId, AssignmentB, AssignmentA, CompletionRequirement.Passed, Teacher, Now),
            PrerequisiteError.InvalidCourseId);
    }

    [Test]
    public void TooLongCourseId_IsRejected()
    {
        string courseId = new('c', Identifiers.MaxLength + 1);

        AssertRejected(
            AssignmentPrerequisite.Create(courseId, AssignmentB, AssignmentA, CompletionRequirement.Passed, Teacher, Now),
            PrerequisiteError.InvalidCourseId);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("teacher@example.com")]
    public void InvalidCreatorId_IsRejected(string? creatorId)
    {
        AssertRejected(
            AssignmentPrerequisite.Create(Course, AssignmentB, AssignmentA, CompletionRequirement.Passed, creatorId, Now),
            PrerequisiteError.InvalidCreatorId);
    }

    [Test]
    public void UnknownCompletionRequirement_IsRejected()
    {
        AssertRejected(
            AssignmentPrerequisite.Create(Course, AssignmentB, AssignmentA, (CompletionRequirement)99, Teacher, Now),
            PrerequisiteError.UnknownCompletionRequirement);
    }

    [Test]
    public void CreationTime_IsStoredInUtc()
    {
        var local = new DateTimeOffset(2026, 11, 8, 13, 0, 0, TimeSpan.FromHours(1));

        AssignmentPrerequisite prerequisite = AssignmentPrerequisite.Create(
            Course, AssignmentB, AssignmentA, CompletionRequirement.Passed, Teacher, local).Value!;

        Assert.That(prerequisite.CreatedAtUtc.Offset, Is.EqualTo(TimeSpan.Zero));
        Assert.That(prerequisite.CreatedAtUtc, Is.EqualTo(local));
    }

    // Neispravan unos daje grešku kao vrednost: nema objekta i nema izuzetka.
    private static void AssertRejected(PrerequisiteResult result, PrerequisiteError expected)
    {
        Assert.Multiple(() =>
        {
            Assert.That(result.IsSuccess, Is.False);
            Assert.That(result.Value, Is.Null);
            Assert.That(result.Error, Is.EqualTo(expected));
        });
    }
}
