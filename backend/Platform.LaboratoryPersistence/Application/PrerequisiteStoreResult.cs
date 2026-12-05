namespace Platform.LaboratoryPersistence.Application;

// LAB-06 only: invalid input is distinct from a successful operation.
// Driver failures are translated by the prerequisite repository adapter.
public sealed class PrerequisiteStoreResult<T>
{
    public bool IsSuccess { get; }
    public T? Value { get; }

    private PrerequisiteStoreResult(bool isSuccess, T? value)
    {
        IsSuccess = isSuccess;
        Value = value;
    }

    public static PrerequisiteStoreResult<T> Success(T value) => new(true, value);
    public static PrerequisiteStoreResult<T> InvalidInput { get; } = new(false, default);
}
