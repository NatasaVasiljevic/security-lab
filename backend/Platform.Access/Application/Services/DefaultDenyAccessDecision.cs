using Platform.Access.Application.Options;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;

namespace Platform.Access.Application.Services;

public sealed class DefaultDenyAccessDecision : IAccessDecision
{
    private readonly IActionCatalog? actionCatalog;
    private readonly IAccessPolicyRegistry? policyRegistry;
    private readonly IAccessAuditWriter? auditWriter;
    private readonly AccessDecisionOptions options;
    private readonly bool hasValidConfiguration;
    private readonly TimeSpan auditTimeout;
    private readonly ILogger<DefaultDenyAccessDecision> logger;

    public DefaultDenyAccessDecision(
        IActionCatalog? actionCatalog,
        IAccessPolicyRegistry? policyRegistry,
        IAccessAuditWriter? auditWriter,
        AccessDecisionOptions? options,
        ILogger<DefaultDenyAccessDecision>? logger = null)
    {
        this.actionCatalog = actionCatalog;
        this.policyRegistry = policyRegistry;
        this.auditWriter = auditWriter;
        this.options = options ?? new AccessDecisionOptions();
        this.logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<DefaultDenyAccessDecision>.Instance;

        if (actionCatalog is null || policyRegistry is null || auditWriter is null || options is null)
        {
            this.logger.LogError(
                "Access decision configuration is incomplete. Missing catalog: {CatalogMissing}, registry: {RegistryMissing}, audit writer: {AuditWriterMissing}, options: {OptionsMissing}.",
                actionCatalog is null, policyRegistry is null, auditWriter is null, options is null);
        }
        else if (options.Validate().Error is { } error)
        {
            this.logger.LogError("Invalid Access decision configuration ({Code}). {Message}", error.Code, error.Message);
        }
        else
        {
            hasValidConfiguration = true;
        }

        auditTimeout = AccessDecisionOptions.IsValidDelay(this.options.AuditTimeout)
            ? this.options.AuditTimeout
            : new AccessDecisionOptions().AuditTimeout;
    }

    public async ValueTask<AccessDecision> DecideAsync(
        AccessRequest request,
        CancellationToken cancellationToken = default)
    {
        var correlationId = NormalizeCorrelationId(request?.CorrelationId);
        request ??= new AccessRequest(null, string.Empty, null, correlationId);

        EvaluationResult evaluation;
        try
        {
            evaluation = await EvaluateAsync(request, correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // Catalog and policy adapters may throw while supplying synchronous metadata.
            logger.LogError("Authorization evaluation failed ({ErrorType}); access denied. CorrelationId: {CorrelationId}",
                exception.GetType().Name, correlationId);
            evaluation = WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
        }

        if (auditWriter is null)
        {
            AccessAuditLog.ReportFailure(logger, AccessErrorCode.DependencyFailure, evaluation.Decision.CorrelationId);
        }
        else
        {
            await AccessAudit.WriteAsync(auditWriter, request, evaluation.Decision, auditTimeout, logger, evaluation.Trace).ConfigureAwait(false);
        }

        return evaluation.Decision;
    }

    private async ValueTask<EvaluationResult> EvaluateAsync(
        AccessRequest request,
        string correlationId,
        CancellationToken cancellationToken)
    {
        if (!hasValidConfiguration || actionCatalog is null || policyRegistry is null ||
            cancellationToken.IsCancellationRequested)
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
        }

        if (!actionCatalog.TryGet(request.Action, out var definition) || definition is null)
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.UnknownAction, correlationId));
        }

        if (!Enum.IsDefined(definition.Scope) ||
            (definition.ResourceType is null && request.Resource is not null) ||
            (definition.ResourceType is not null &&
             (request.Resource is null ||
              !string.Equals(definition.ResourceType, request.Resource.Type, StringComparison.Ordinal))))
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
        }

        if (definition.Scope != ActionScope.Public)
        {
            if (request.Subject is null)
            {
                return WithoutTrace(AccessDecision.Deny(AccessDenialReason.Unauthenticated, correlationId));
            }

            if (request.Subject.State != AccountState.Active)
            {
                return WithoutTrace(AccessDecision.Deny(AccessDenialReason.AccountNotActive, correlationId));
            }
        }

        if (!policyRegistry.TryGet(request.Action, out var policy) || policy is null)
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.NoPolicy, correlationId));
        }

        var policyId = policy.Id;
        var policyVersion = policy.Version;
        if (string.IsNullOrWhiteSpace(policyId) || string.IsNullOrWhiteSpace(policyVersion))
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
        }

        if (policy is IOutcomeAccessPolicy outcomePolicy)
        {
            var outcome = await AccessOperation.RunAsync(
                token => outcomePolicy.EvaluateOutcomeAsync(request, token), options.PolicyTimeout, cancellationToken)
                .ConfigureAwait(false);
            return outcome.Error is not null || cancellationToken.IsCancellationRequested
                ? WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId))
                : ToDecision(outcome.Value, policyId, policyVersion, correlationId);
        }

        var result = await AccessOperation.RunAsync(
            token => policy.EvaluateAsync(request, token), options.PolicyTimeout, cancellationToken).ConfigureAwait(false);
        if (result.Error is not null || cancellationToken.IsCancellationRequested)
        {
            return WithoutTrace(AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
        }

        var decision = result.Value
            ? AccessDecision.Allow(policyId, correlationId, policyVersion)
            : AccessDecision.Deny(AccessDenialReason.PolicyDenied, correlationId, policyVersion, policyId);
        return WithoutTrace(decision);
    }

    private static EvaluationResult ToDecision(
        PolicyResult? result,
        string policyId,
        string policyVersion,
        string correlationId)
    {
        if (result is null || !Enum.IsDefined(result.Outcome))
        {
            return new(
                AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId, policyVersion),
                result?.Trace);
        }

        var decision = result.Outcome switch
        {
            PolicyOutcome.Permit => result.Reason == AccessDenialReason.None
                ? AccessDecision.Allow(policyId, correlationId, policyVersion) with
                {
                    GrantId = result.GrantId,
                    CourseId = result.CourseId
                }
                : AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId, policyVersion),
            PolicyOutcome.Indeterminate => AccessDecision.Deny(
                    PolicyReason(result.Reason, AccessDenialReason.MissingAttribute),
                    correlationId,
                    policyVersion,
                    policyId),
            _ => AccessDecision.Deny(
                    PolicyReason(result.Reason, AccessDenialReason.NotPermitted),
                    correlationId,
                    policyVersion,
                    policyId)
        };
        return new(decision, result.Trace);
    }

    private static AccessDenialReason PolicyReason(AccessDenialReason reason, AccessDenialReason fallback) =>
        reason is AccessDenialReason.NotPermitted
            or AccessDenialReason.ContextMismatch
            or AccessDenialReason.MissingAttribute
            or AccessDenialReason.PolicyDenied
            or AccessDenialReason.PolicyError
            ? reason
            : fallback;

    private static string NormalizeCorrelationId(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            return Guid.NewGuid().ToString("N");
        }

        var bounded = correlationId[..Math.Min(correlationId.Length, 64)];
        return Regex.Replace(bounded, @"[^\u0021-\u007E]", "_");
    }

    private static EvaluationResult WithoutTrace(AccessDecision decision) =>
        new(decision, null);

    private sealed record EvaluationResult(AccessDecision Decision, DecisionTrace? Trace);
}
