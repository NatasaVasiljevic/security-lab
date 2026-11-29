using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Infrastructure.Catalog;
using Platform.Access.Infrastructure.Policies;

namespace Platform.Access.Composition;

internal sealed class AccessConfigurationStartupCheck(
    IActionCatalog catalog,
    InMemoryAccessPolicyRegistry registry,
    InMemoryActionCatalog actionCatalog,
    AccessConfigurationOptions options,
    ILogger<AccessConfigurationStartupCheck> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        registry.Freeze();
        actionCatalog.Freeze();
        var uncovered = AccessConfigurationValidator.Validate(catalog, registry.RegisteredActions, options);

        var missingContextualRules = ContextualAccessRules.RequiredActions
            .Where(action =>
                !registry.TryGet(action, out var policy) ||
                policy is not ContextualAccessPolicy { HasContextualRules: true })
            .OrderBy(action => action, StringComparer.Ordinal)
            .ToArray();

        if (missingContextualRules.Length > 0)
        {
            throw new AccessConfigurationException(
                $"Required G8 contextual rules are missing for: {string.Join(", ", missingContextualRules)}.");
        }

        if (uncovered.Count > 0)
        {
            logger.LogWarning(
                "{Count} catalog action(s) have no access policy and will be denied (NoPolicy): {Actions}",
                uncovered.Count,
                string.Join(", ", uncovered));
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
