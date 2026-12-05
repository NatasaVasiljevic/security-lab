namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetRequestQueue
{
    bool TryEnqueue(string normalizedEmail);

    IAsyncEnumerable<string> ReadAllAsync(
        CancellationToken cancellationToken = default);
}
