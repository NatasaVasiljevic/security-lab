using Team21.Acc.Core.Common;

namespace Team21.Acc.Core.Courses;

public class Course : BaseEntity
{
    public const int MaxCodeLength = 32;
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 4000;

    // Used by the factory and by EF when loading an existing course.
    private Course() { }

    public static Result<Course> Create(string? code, string? name, string? description, Guid createdBy)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Error.Validation("Course code is required.");

        code = code.Trim().ToUpperInvariant();
        if (code.Length > MaxCodeLength)
            return Error.Validation("Course code is too long.");

        if (string.IsNullOrWhiteSpace(name))
            return Error.Validation("Course name is required.");

        name = name.Trim();
        description = description?.Trim() ?? string.Empty;

        if (name.Length > MaxNameLength)
            return Error.Validation("Course name is too long.");
        if (description.Length > MaxDescriptionLength)
            return Error.Validation("Course description is too long.");
        if (createdBy == Guid.Empty)
            return Error.Validation("A course creator is required.");

        return new Course
        {
            Code = code,
            Name = name,
            Description = description,
            CreatedBy = createdBy
        };
    }

    public string Code { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;
    public CourseStatus Status { get; private set; } = CourseStatus.Active;
    public DateTime? ArchivedAt { get; private set; }
    public Guid? ArchivedBy { get; private set; }

    /// <summary>
    /// Enrollment services must check this against the current persisted course before adding a member.
    /// Archiving does not revoke or remove existing memberships or results.
    /// </summary>
    public bool CanEnroll => Status == CourseStatus.Active && !IsDeleted;

    /// <summary>Repeated archiving preserves the original archive actor and time.</summary>
    public Result Archive(Guid archivedBy)
    {
        if (archivedBy == Guid.Empty)
            return Error.Validation("An archive actor is required.");
        if (IsDeleted)
            return Error.NotFound("Course not found.");
        if (Status == CourseStatus.Archived)
            return Result.Success();

        Status = CourseStatus.Archived;
        ArchivedAt = DateTime.UtcNow;
        ArchivedBy = archivedBy;
        UpdatedBy = archivedBy;
        return Result.Success();
    }
}
