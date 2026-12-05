namespace Platform.Identity.Models.Accounts;

public abstract record AccountOperationResult<T>
{
    private AccountOperationResult() { }

    public sealed record Success(T Value) : AccountOperationResult<T>;
    public sealed record Failure : AccountOperationResult<T>;
    public sealed record Canceled : AccountOperationResult<T>;
}
