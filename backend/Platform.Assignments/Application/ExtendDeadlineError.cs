namespace Platform.Assignments.Application;

// ASN-06 TIM 15
// Why an extension was not made. The API layer maps these to HTTP codes; suggested mapping:
// Forbidden -> 403, InvalidStudent / InvalidDeadline -> 400,
// Archived / NotEnrolled / Conflict -> 409, StorageFailed -> 503.
public enum ExtendDeadlineError
{
    /// <summary>Unknown caller, unknown assignment, or the caller may not extend. Always the same error.</summary>
    Forbidden = 1,

    /// <summary>The student ID is not in the allowed format.</summary>
    InvalidStudent = 2,

    /// <summary>The assignment is archived.</summary>
    Archived = 3,

    /// <summary>The student is not an active member of the course.</summary>
    NotEnrolled = 4,

    /// <summary>The new deadline is not later than the current one, or is not in the future.</summary>
    InvalidDeadline = 5,

    /// <summary>The deadline was changed by someone else in the meantime; nothing was stored.</summary>
    Conflict = 6,

    /// <summary>The deadline and audit entry could not be stored.</summary>
    StorageFailed = 7
}
