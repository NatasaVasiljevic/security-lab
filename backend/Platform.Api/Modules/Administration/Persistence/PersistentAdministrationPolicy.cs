using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access;
using Platform.Api.Modules.Administration.Integration;

namespace Platform.Api.Modules.Administration.Persistence;

public sealed record AdministrationDatabase(string ConnectionString)
{
    public override string ToString() => "AdministrationDatabase (redacted)";
}

/// <summary>A singleton policy opens a fresh, short-lived database session per decision.</summary>
public sealed class PersistentAdministrationPolicy(AdministrationDatabase database, IAccountReader accounts,
    ILogger<PersistentAdministrationPolicy> logger, ITrustedCourseDirectory? courses = null) : IAccessPolicy
{
    public string Id => "adm08.persisted.scoped.delegation";
    public string Version => "v1"; // central Access audit metadata format

    public async ValueTask<bool> EvaluateAsync(AccessRequest request, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested) return false;
        using var diagnostics = CourseworkDependency.Observe(logger, request.CorrelationId);
        if (courses is not null && (request.Resource?.Type != "course" || !Guid.TryParse(request.Resource.Id, out var id) ||
            await courses.FindAsync(id, cancellationToken) is not { Status: PortStatus.Ok, Value.Active: true } trusted || trusted.Value.Id != id))
            return false;
        // The Access engine cancels the policy before PostgreSQL's own timeout.
        // Report the timeout at cancellation, even if the driver is still unwinding.
        var warned = 0;
        void Warn(string phase)
        {
            if (Interlocked.Exchange(ref warned, 1) != 0) return;
            logger.LogWarning("ADM-08 administration store did not complete. StorePhase: {StorePhase}. CorrelationId: {CorrelationId}",
                phase, request.CorrelationId);
        }

        using var onCancel = cancellationToken.Register(() => Warn("Cancelled"));
        var opened = await PostgresAdministrationSession.OpenAsync(database.ConnectionString, accounts, cancellationToken);
        if (opened.Value is not { } openedSession)
        {
            Warn(cancellationToken.IsCancellationRequested ? "Cancelled" : "Open");
            return false;
        }
        // An opened connection must be disposed even if cancellation wins immediately after open.
        await using var session = openedSession;
        if (cancellationToken.IsCancellationRequested) { Warn("Cancelled"); return false; }
        var allowed = await new AdministrationPolicy(accounts, session).EvaluateAsync(request, cancellationToken);
        if (cancellationToken.IsCancellationRequested) { Warn("Cancelled"); return false; }
        if (!session.HasStorageFailure) return allowed;
        Warn("Query");
        return false;
    }
}
