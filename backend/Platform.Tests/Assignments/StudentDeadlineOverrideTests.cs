using Platform.Assignments.Domain.Enums;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.Results;

namespace Platform.Tests.Assignments;

// ASN-06 TIM 15
[TestFixture]
public sealed class StudentDeadlineOverrideTests
{
    private static readonly DateTimeOffset Previous = new(2026, 11, 9, 23, 59, 59, TimeSpan.Zero);

    [Test]
    public void Create_WithValidValues_KeepsPreviousDeadlineAndActor()
    {
        var result = StudentDeadlineOverride.Create(
            Guid.NewGuid(),
            "student-1",
            Previous.AddDays(2),
            Previous,
            "teacher-1",
            Previous.AddDays(-1));

        var value = result is Result<StudentDeadlineOverride, OverrideCreationError>.Success success
            ? success.Value
            : null;

        Assert.Multiple(() =>
        {
            Assert.That(value, Is.Not.Null);
            Assert.That(value!.DueAtUtc, Is.EqualTo(Previous.AddDays(2)));
            Assert.That(value.PreviousDueAtUtc, Is.EqualTo(Previous));
            Assert.That(value.ExtendedById, Is.EqualTo("teacher-1"));
        });
    }

    [Test]
    public void Create_WhenDeadlineIsNotLaterThanPrevious_ReturnsInvalidDeadline()
    {
        var result = StudentDeadlineOverride.Create(
            Guid.NewGuid(), "student-1", Previous, Previous, "teacher-1", Previous);

        Assert.That(ErrorOf(result), Is.EqualTo(OverrideCreationError.InvalidDeadline));
    }

    [Test]
    public void Create_WithEmptyAssignmentId_ReturnsInvalidAssignment()
    {
        var result = StudentDeadlineOverride.Create(
            Guid.Empty, "student-1", Previous.AddDays(1), Previous, "teacher-1", Previous);

        Assert.That(ErrorOf(result), Is.EqualTo(OverrideCreationError.InvalidAssignment));
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("student 1")]
    [TestCase("student-1\n")]
    [TestCase("stud'; DROP TABLE x;--")]
    public void Create_WithInvalidStudentId_ReturnsInvalidStudent(string studentId)
    {
        var result = StudentDeadlineOverride.Create(
            Guid.NewGuid(), studentId, Previous.AddDays(1), Previous, "teacher-1", Previous);

        Assert.That(ErrorOf(result), Is.EqualTo(OverrideCreationError.InvalidStudent));
    }

    [Test]
    public void Create_WithInvalidExtenderId_ReturnsInvalidExtender()
    {
        var result = StudentDeadlineOverride.Create(
            Guid.NewGuid(), "student-1", Previous.AddDays(1), Previous, "teacher 1", Previous);

        Assert.That(ErrorOf(result), Is.EqualTo(OverrideCreationError.InvalidExtender));
    }

    private static OverrideCreationError? ErrorOf(
        Result<StudentDeadlineOverride, OverrideCreationError> result)
        => result is Result<StudentDeadlineOverride, OverrideCreationError>.Failure failure
            ? failure.Error
            : null;
}
