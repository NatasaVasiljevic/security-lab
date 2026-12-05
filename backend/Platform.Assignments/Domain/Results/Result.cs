namespace Platform.Assignments.Domain.Results;

// ASN-06 TIM 15
// Result Pattern: an expected failure is returned as a value, never thrown.
// There is no shared Result type in the repository yet; if the team agrees on one, replace this file.
// The constructor is private, so only Success and Failure exist, and callers must handle both
// with pattern matching (there is no Value property that could fail when read).
public abstract record Result<TValue, TError>
{
    private Result()
    {
    }

    public sealed record Success(TValue Value) : Result<TValue, TError>;

    public sealed record Failure(TError Error) : Result<TValue, TError>;

    public static Result<TValue, TError> Ok(TValue value) => new Success(value);

    public static Result<TValue, TError> Fail(TError error) => new Failure(error);
}
