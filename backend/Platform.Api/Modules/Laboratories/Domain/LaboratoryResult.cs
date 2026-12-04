using System.Diagnostics.CodeAnalysis;

namespace Platform.Api.Modules.Laboratories.Domain;

public enum LaboratoryError
{
    EmptyId,
    EmptyCourseId,
    EmptyCreatorId,
    InvalidStatus,
    MissingCreationTime,
    EmptyTitle,
    TitleTooLong
}

public sealed record LaboratoryResult
{
    private LaboratoryResult(Laboratory? laboratory, LaboratoryError? error)
    {
        Laboratory = laboratory;
        Error = error;
    }
    public Laboratory? Laboratory { get; }
    public LaboratoryError? Error { get; }
    [MemberNotNullWhen(true, nameof(Laboratory))]
    public bool IsSuccess => Laboratory is not null;
    public static LaboratoryResult Success(Laboratory laboratory) => new(laboratory, null);
    public static LaboratoryResult Failure(LaboratoryError error) => new(null, error);
}
