namespace Platform.Prerequisites.Domain;

public sealed record PrerequisiteAccessResult(
    bool IsUnlocked,
    IReadOnlyList<Guid> MissingPrerequisites)
{
    public PrerequisiteAccessError? Error { get; private init; }

    public bool IsSuccess => Error is null;

    public static PrerequisiteAccessResult Failure(
        PrerequisiteAccessError error)
    {
        return new PrerequisiteAccessResult(
            false,
            Array.Empty<Guid>())
        {
            Error = error
        };
    }
}