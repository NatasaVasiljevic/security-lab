using Microsoft.Extensions.DependencyInjection.Extensions;
using Platform.Access.Contracts;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;
using Platform.Identity.Models.Audit;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Domain.Enums;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Security.RevisionAuthorization;

public static class RevisionAuditForwarding
{
    public static AccessResult AddRevisionAuditForwarding(this IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(RevisionAuditForwardingMarker)))
            return AccessResult.Success;

        var original = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IAccessAuditWriter));
        if (original is null)
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                "Register Access before REV-05 authorization.");
        if (original.Lifetime != ServiceLifetime.Singleton)
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                "The Access audit lifetime changed; review the REV-05 adapter.");

        services.AddHttpContextAccessor();
        services.TryAddScoped<IRevisionAuditContextProvider, RevisionAuditContextProvider>();
        services.AddSingleton<RevisionAuditForwardingMarker>();
        services.Replace(ServiceDescriptor.Singleton<IAccessAuditWriter>(provider =>
        {
            var inner = (IAccessAuditWriter)(original.ImplementationInstance ??
                original.ImplementationFactory?.Invoke(provider) ??
                ActivatorUtilities.CreateInstance(provider, original.ImplementationType!));
            return new RevisionAuditForwarder(inner, provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetService<ILogger<RevisionAuditForwarder>>() ?? NullLogger<RevisionAuditForwarder>.Instance,
                original.ImplementationInstance is null);
        }));
        return AccessResult.Success;
    }

    private sealed class RevisionAuditForwardingMarker;
}

/// <summary>
/// Preserves the Access audit pipeline and resolves the public trusted Audit writer
/// per operation. No scoped writer or database is captured by singleton Access.
/// Denials remain denied even if auditing is unavailable, following the Access contract.
/// </summary>
public sealed class RevisionAuditForwarder(IAccessAuditWriter inner, IServiceScopeFactory scopes,
    ILogger<RevisionAuditForwarder> logger, bool ownsInner = false) : IAccessAuditWriter, IDisposable
{
    public async ValueTask WriteAsync(AccessRequest request, AccessDecision decision,
        CancellationToken cancellationToken = default)
    {
        // Observe completion before forwarding, including a synchronous failure in a legacy writer.
        var original = WriteOriginalAsync();
        await original.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (RevisionAuditEventFactory.CreateDeniedEvent(request, decision) is { } draft)
        {
            var forwarded = await PersistenceOperation.RunAsync(async () =>
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await using var scope = scopes.CreateAsyncScope();
                var writer = scope.ServiceProvider.GetService<ITrustedAuditWriter>();
                if (writer is null)
                {
                    logger.LogError("REV-05 audit unavailable: trusted writer is not registered. CorrelationId: {CorrelationId}",
                        decision.CorrelationId);
                }
                else
                {
                    var contextResult = scope.ServiceProvider.GetRequiredService<IRevisionAuditContextProvider>().GetContext();
                    if (contextResult is AuditMappingResult<AuditContext>.Success created)
                    {
                        var result = await writer.WriteAsync(draft, created.Value, timeout.Token);
                        if (!result.IsRecorded)
                            logger.LogError("REV-05 audit was not recorded. Status: {Status}. CorrelationId: {CorrelationId}",
                                result.Status, created.Value.CorrelationId);
                    }
                    else
                        logger.LogError("REV-05 audit context unavailable. CorrelationId: {CorrelationId}",
                            decision.CorrelationId);
                }
                return true;
            });
            if (forwarded is not PersistenceResult<bool>.Success)
                logger.LogError("REV-05 audit forwarding failed. CorrelationId: {CorrelationId}", decision.CorrelationId);
        }

        // Preserve the original Access writer's completion after attempting the independent REV audit.
        await original;

        async Task WriteOriginalAsync() => await inner.WriteAsync(request, decision, cancellationToken);
    }

    public void Dispose()
    {
        if (ownsInner) (inner as IDisposable)?.Dispose();
    }
}
