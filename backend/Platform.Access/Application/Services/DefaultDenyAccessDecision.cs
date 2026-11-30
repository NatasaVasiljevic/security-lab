using Platform.Access.Application.Options;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;

namespace Platform.Access.Application.Services;

public sealed class DefaultDenyAccessDecision : IAccessDecision
{
    private readonly IActionCatalog actionCatalog;
    private readonly IAccessPolicyRegistry policyRegistry;
    private readonly IAccessAuditWriter auditWriter;
    private readonly AccessDecisionOptions options;
    private readonly bool validOptions;
    private readonly TimeSpan auditTimeout;
    private readonly ILogger<DefaultDenyAccessDecision> logger;

    public DefaultDenyAccessDecision(
        IActionCatalog actionCatalog,
        IAccessPolicyRegistry policyRegistry,
        IAccessAuditWriter auditWriter,
        AccessDecisionOptions options,
        ILogger<DefaultDenyAccessDecision>? logger = null)
    {
        this.actionCatalog = actionCatalog;
        this.policyRegistry = policyRegistry;
        this.auditWriter = auditWriter;
        this.options = options ?? new AccessDecisionOptions();
        validOptions = options is not null && options.Validate().Error is null;
        auditTimeout = AccessDecisionOptions.IsValidDelay(this.options.AuditTimeout)
            ? this.options.AuditTimeout
            : new AccessDecisionOptions().AuditTimeout;
        this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<DefaultDenyAccessDecision>.Instance;
    }

    public async ValueTask<AccessDecision> DecideAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        var correlationId = NormalizeCorrelationId(request?.CorrelationId);
        request ??= new AccessRequest(null, string.Empty, null, correlationId);

        AccessDecision decision;
        try
        {
            decision = await EvaluateAsync(request, correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Catalog and policy adapters may throw while supplying synchronous metadata.
            logger.LogError("Authorization evaluation failed ({ErrorType}); access denied. CorrelationId: {CorrelationId}",
                exception.GetType().Name, correlationId);
            decision = AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId);
        }

        await AccessAudit.WriteAsync(auditWriter, request, decision, auditTimeout, logger).ConfigureAwait(false);
        return decision;
    }

    private async ValueTask<AccessDecision> EvaluateAsync(
        AccessRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!validOptions || cancellationToken.IsCancellationRequested)
        {
            return AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId);
        }

        if (!actionCatalog.TryGet(request.Action, out var definition) || definition is null)
        {
            return AccessDecision.Deny(AccessDenialReason.UnknownAction, correlationId);
        }

        if (!Enum.IsDefined(definition.Scope) ||
            (definition.ResourceType is null && request.Resource is not null) ||
            (definition.ResourceType is not null &&
             (request.Resource is null ||
              !string.Equals(definition.ResourceType, request.Resource.Type, StringComparison.Ordinal))))
        {
            return AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId);
        }

        if (definition.Scope != ActionScope.Public)
        {
            if (request.Subject is null)
            {
                return AccessDecision.Deny(AccessDenialReason.Unauthenticated, correlationId);
            }

            if (request.Subject.State != AccountState.Active)
            {
                return AccessDecision.Deny(AccessDenialReason.AccountNotActive, correlationId);
            }
        }

        if (!policyRegistry.TryGet(request.Action, out var policy) || policy is null)
        {
            return AccessDecision.Deny(AccessDenialReason.NoPolicy, correlationId);
        }

        var policyId = policy.Id;
        var policyVersion = policy.Version;
        if (string.IsNullOrWhiteSpace(policyId) || string.IsNullOrWhiteSpace(policyVersion))
        {
            return AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId);
        }

        var result = await AccessOperation.RunAsync(
            token => policy.EvaluateAsync(request, token), options.PolicyTimeout, cancellationToken).ConfigureAwait(false);
        if (result.Error is not null || cancellationToken.IsCancellationRequested)
        {
            return AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId);
        }

        return result.Value
            ? AccessDecision.Allow(policyId, correlationId, policyVersion)
            : AccessDecision.Deny(AccessDenialReason.PolicyDenied, correlationId, policyVersion, policyId);
    }

    private static string NormalizeCorrelationId(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            return Guid.NewGuid().ToString("N");
        }

        var bounded = correlationId[..Math.Min(correlationId.Length, 64)];
        return Regex.Replace(bounded, @"[^\u0021-\u007E]", "_");
    }
}
