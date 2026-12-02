using Platform.Api.Modules.Laboratories.Application;
using Platform.LabVisibility.Contracts;

namespace Laboratories.Tests;

// LAB-03 (KT2) preimenovanje: svaki ishod politike ima svoj stabilan kod i svoj test.
[TestFixture]
public sealed class LabRenamePolicyTests
{
    private static readonly Guid CourseId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    [Test]
    public void DecideRename_WhenTeacherOnCourseIsCreator_Allows()
    {
        LabRenameDecision decision = LabRenamePolicy.DecideRename(CourseId, CourseRole.Teacher, isCreator: true);

        Assert.That(decision, Is.EqualTo(new LabRenameDecision(true, LabRenameCodes.CourseTeacher)));
    }

    [Test]
    public void DecideRename_WhenTeacherOnCourseIsNotCreator_Denies()
    {
        LabRenameDecision decision = LabRenamePolicy.DecideRename(CourseId, CourseRole.Teacher, isCreator: false);

        Assert.That(decision, Is.EqualTo(new LabRenameDecision(false, LabRenameCodes.NotOwner)));
    }

    [TestCase(CourseRole.Student)]
    [TestCase(CourseRole.None)]
    public void DecideRename_WhenNotTeacherOnCourse_DeniesEvenCreator(CourseRole role)
    {
        // I autor koji je na kursu samo student ili vise nije clan ne menja laboratoriju.
        LabRenameDecision decision = LabRenamePolicy.DecideRename(CourseId, role, isCreator: true);

        Assert.That(decision, Is.EqualTo(new LabRenameDecision(false, LabRenameCodes.NotCourseTeacher)));
    }

    [Test]
    public void DecideRename_WhenLaboratoryHasNoCourse_DeniesEvenTeacherCreator()
    {
        LabRenameDecision decision = LabRenamePolicy.DecideRename(Guid.Empty, CourseRole.Teacher, isCreator: true);

        Assert.That(decision, Is.EqualTo(new LabRenameDecision(false, LabRenameCodes.NoCourse)));
    }

    [Test]
    public void DecideRename_WithUnknownRole_DeniesByDefault()
    {
        LabRenameDecision decision = LabRenamePolicy.DecideRename(CourseId, (CourseRole)99, isCreator: true);

        Assert.That(decision.Allowed, Is.False);
    }
}
