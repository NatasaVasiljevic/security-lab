namespace Platform.Prerequisites.Domain;

public sealed class PrerequisiteRepositoryResult<T>
{
    public bool IsSuccess { get; }

    public T? Value { get; }

    public PrerequisiteRepositoryError? Error { get; }

    private PrerequisiteRepositoryResult(
        bool isSuccess,
        T? value,
        PrerequisiteRepositoryError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public static PrerequisiteRepositoryResult<T> Success(T value)
    {
        return new PrerequisiteRepositoryResult<T>(
            true, value, null);
    }

    public static PrerequisiteRepositoryResult<T> Failure(
        PrerequisiteRepositoryError error)
    {
        return new PrerequisiteRepositoryResult<T>(
            false, default, error);
    }
}