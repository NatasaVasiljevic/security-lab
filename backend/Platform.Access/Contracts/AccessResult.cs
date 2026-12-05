using Platform.Access.Domain.Enums;
namespace Platform.Access.Contracts;

public sealed class AccessResult
{
    private AccessResult(AccessError? error) => Error = error;

    public AccessError? Error { get; }

    public static AccessResult Success { get; } = new(null);

    public static AccessResult Failure(AccessErrorCode code, string message) => new(new AccessError(code, message));
}

/// <summary>
/// An operation result. A successful result can carry a null value when absence is valid.
/// Check <see cref="Error"/> to distinguish a failure from a successful null value.
/// </summary>
public sealed class AccessResult<T>
{
    private AccessResult(T? value, AccessError? error) => (Value, Error) = (value, error);

    public T? Value { get; }
    public AccessError? Error { get; }

    public static AccessResult<T> Success(T? value) => new(value, null);

    public static AccessResult<T> Failure(AccessErrorCode code, string message) => Failure(new AccessError(code, message));

    public static AccessResult<T> Failure(AccessError error) => new(default, error);
}
