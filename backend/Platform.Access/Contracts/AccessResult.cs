namespace Platform.Access.Contracts;

public enum AccessErrorCode
{
    InvalidDefinition,
    DuplicateAction,
    UnknownAction,
    InvalidPolicy,
    DuplicatePolicy,
    RegistrationClosed,
    InvalidConfiguration,
    InvalidTimeout,
    InvalidEndpoint,
    InvalidInput,
    InvalidSubject,
    Cancelled,
    Timeout,
    DependencyFailure
}

public sealed record AccessError(AccessErrorCode Code, string Message);

public sealed class AccessResult
{
    private AccessResult(AccessError? error) => Error = error;

    public AccessError? Error { get; }

    public static AccessResult Success { get; } = new(null);

    public static AccessResult Failure(AccessErrorCode code, string message) => new(new AccessError(code, message));
}

public sealed class AccessResult<T>
{
    private AccessResult(T? value, AccessError? error) => (Value, Error) = (value, error);

    public T? Value { get; }
    public AccessError? Error { get; }

    public static AccessResult<T> Success(T? value) => new(value, null);

    public static AccessResult<T> Failure(AccessError error) => new(default, error);
}
