namespace Platform.Authoring.Domain;

//an operation returns either a value or an expected error code
//callers handle business failures without throwing exceptions

public abstract record AuthoringResult<T>
{
    private AuthoringResult() {}
    public sealed record Success(T value) : AuthoringResult<T>;

    public sealed record Failure(string code) : AuthoringResult<T>;

    //continues with the next step only when this one succeeded; a failure is passed on unchanged
    public AuthoringResult<TOut> Bind<TOut>(Func<T, AuthoringResult<TOut>> next) =>
        this is Success success
            ? next(success.value)
            : new AuthoringResult<TOut>.Failure(this is Failure failure ? failure.code : AuthoringErrorCodes.InvalidId);
}

//the same idea for operations that produce no value (storing a draft)
public abstract record AuthoringResult
{
    private AuthoringResult() {}
    public sealed record Success : AuthoringResult;

    public sealed record Failure(string code) : AuthoringResult;
}

public static class AuthoringResults
{
    //the whole list, or the first failure
    public static AuthoringResult<IReadOnlyList<T>> Collect<T>(IEnumerable<AuthoringResult<T>> results)
    {
        var items = new List<T>();
        foreach (var result in results)
        {
            if (result is AuthoringResult<T>.Failure failure)
                return new AuthoringResult<IReadOnlyList<T>>.Failure(failure.code);
            if (result is AuthoringResult<T>.Success success)
                items.Add(success.value);
        }
        return new AuthoringResult<IReadOnlyList<T>>.Success(items);
    }

    //drops the value of a result: success stays success, a failure keeps its code
    public static AuthoringResult WithoutValue<T>(AuthoringResult<T> result) =>
        result is AuthoringResult<T>.Failure failure
            ? new AuthoringResult.Failure(failure.code)
            : new AuthoringResult.Success();
}
