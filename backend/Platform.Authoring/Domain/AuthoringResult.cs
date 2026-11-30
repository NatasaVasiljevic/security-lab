namespace Platform.Authoring.Domain;

//an operation returns either a value or an expected error code
//callers handle business failures without throwing exceptions

public abstract record AuthoringResult<T>
{
    private AuthoringResult() {}
    public sealed record Success(T value) : AuthoringResult<T>;

    public sealed record Failure(string code) : AuthoringResult<T>;
}