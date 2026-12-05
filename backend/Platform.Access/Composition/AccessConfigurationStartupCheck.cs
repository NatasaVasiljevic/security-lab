using Platform.Access.Domain.Enums;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Application.Rules;
using Platform.Access.Infrastructure.Catalog;
using Platform.Access.Infrastructure.Policies;

namespace Platform.Access.Composition;

internal sealed class AccessConfigurationStartupCheck(
    IServiceProvider services,
    ILogger<AccessConfigurationStartupCheck>? startupLogger = null) : IHostedLifecycleService
{
    private readonly ILogger<AccessConfigurationStartupCheck> logger =
        startupLogger ?? NullLogger<AccessConfigurationStartupCheck>.Instance;
    private readonly object validationLock = new();
    private AccessResult? validation;

    public AccessResult Validate()
    {
        lock (validationLock)
        {
            if (validation is not null)
            {
                return validation;
            }

            try
            {
                return validation = ValidateConfiguration();
            }
            catch (Exception exception)
            {
                // DI can throw while activating consumer-owned policies and adapters.
                logger.LogError("Access configuration dependency failed ({ErrorType}).", exception.GetType().Name);
                return validation = AccessResult.Failure(AccessErrorCode.DependencyFailure,
                    "An Access configuration dependency failed.");
            }
        }
    }

    private AccessResult ValidateConfiguration()
    {
        var registrationError = services.GetServices<AccessServiceCollectionExtensions.AccessRegistrationFailure>()
            .FirstOrDefault()?.Error;
        if (registrationError is not null)
        {
            return AccessResult.Failure(registrationError.Code, registrationError.Message);
        }

        var timeouts = services.GetRequiredService<AccessDecisionOptions>().Validate();
        if (timeouts.Error is not null)
        {
            return timeouts;
        }

        var catalog = services.GetRequiredService<AccessResult<InMemoryActionCatalog>>();
        var registry = services.GetRequiredService<AccessResult<InMemoryAccessPolicyRegistry>>();
        if ((catalog.Error ?? registry.Error) is { } error)
        {
            return AccessResult.Failure(error.Code, error.Message);
        }

        services.GetRequiredService<InMemoryActionCatalog>().Freeze();
        var configuredRegistry = services.GetRequiredService<InMemoryAccessPolicyRegistry>();
        configuredRegistry.Freeze();

        var result = AccessConfigurationValidator.Validate(
            services.GetRequiredService<IActionCatalog>(),
            configuredRegistry.RegisteredActions,
            services.GetRequiredService<AccessConfigurationOptions>());

        if (result.Error is { } configurationError)
        {
            return AccessResult.Failure(configurationError.Code, configurationError.Message);
        }

        var missingContextualRules = ContextualAccessRules.RequiredActions
            .Where(action =>
                !configuredRegistry.TryGet(action, out var policy) ||
                policy is not ContextualAccessPolicy { HasContextualRules: true })
            .OrderBy(action => action, StringComparer.Ordinal)
            .ToArray();

        if (missingContextualRules.Length > 0)
        {
            return AccessResult.Failure(AccessErrorCode.InvalidConfiguration,
                $"Required G8 contextual rules are missing for: {string.Join(", ", missingContextualRules)}.");
        }

        if (result.Value is { Count: > 0 } uncovered)
        {
            logger.LogWarning(
                "{Count} catalog action(s) have no access policy and will be denied (NoPolicy): {Actions}",
                uncovered.Count, string.Join(", ", uncovered));
        }

        return AccessResult.Success;
    }
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        var result = Validate();
        // Generic Host requires a faulted startup task to stop before any StartAsync runs.
        // Executable hosts can use the explicit validation result before starting.
        return result.Error is { } error
            ? Task.FromException(new AccessConfigurationException(error.Message))
            : Task.CompletedTask;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
