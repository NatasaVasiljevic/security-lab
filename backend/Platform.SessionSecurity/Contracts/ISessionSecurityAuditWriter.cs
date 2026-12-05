// IDN-11 TIM 09
namespace Platform.SessionSecurity.Contracts;

/// <summary>
/// AUD-01: writes session security audit records. Returns false for a failed or cancelled write;
/// implementations never raise an error for their own failures (#323). A rotation whose record was
/// not written is not reported as successful and its replacement is never activated (fail-closed,
/// see <see cref="IRotateSessionUseCase"/>).
/// </summary>
public interface ISessionSecurityAuditWriter
{
    ValueTask<bool> TryWriteAsync(
        SessionSecurityAuditEntry entry,
        CancellationToken cancellationToken = default);
}
