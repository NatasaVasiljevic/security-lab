using System.Diagnostics.CodeAnalysis;

namespace Platform.AssignmentPrerequisites.Domain;

// ASN-07: zašto preduslov nije mogao da se napravi. Vraća se kao vrednost, ne kao izuzetak.
public enum PrerequisiteError
{
    InvalidCourseId = 1,
    MissingAssignmentId = 2,
    MissingRequiredAssignmentId = 3,
    SelfReference = 4,
    UnknownCompletionRequirement = 5,
    InvalidCreatorId = 6
}

// ASN-07: ishod AssignmentPrerequisite.Create (result pattern, kao OverviewResult u ASN-02).
public sealed class PrerequisiteResult
{
    private PrerequisiteResult(AssignmentPrerequisite? value, PrerequisiteError? error)
    {
        Value = value;
        Error = error;
    }

    // Postoji samo kada je IsSuccess tačno.
    public AssignmentPrerequisite? Value { get; }

    // Postoji samo kada IsSuccess nije tačno.
    public PrerequisiteError? Error { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess => Value is not null;

    internal static PrerequisiteResult Success(AssignmentPrerequisite value) => new(value, null);

    internal static PrerequisiteResult Failure(PrerequisiteError error) => new(null, error);
}
