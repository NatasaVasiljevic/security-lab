using Team21.Acc.Core.Courses;

namespace Team21.Acc.Tests.Support;

internal static class CourseFixture
{
    internal static Course Create(string code, string name, string? description, Guid createdBy, Guid? id = null)
    {
        var result = Course.Create(code, name, description, createdBy);
        Assert.That(result.IsSuccess, Is.True, result.Error?.Message);
        var course = result.Value!;
        if (id is { } fixedId)
            course.Id = fixedId;
        return course;
    }
}
