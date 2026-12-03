namespace Platform.Identity.Interfaces.Login;

public interface ILogoutService
{
    public Task ExecuteAsync(string? rawToken, string correlationId, CancellationToken ct = default);
}