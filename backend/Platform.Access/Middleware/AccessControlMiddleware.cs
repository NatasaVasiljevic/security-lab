using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Platform.Access.Application.Options;
using Platform.Access.Application.Services;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Middleware;

public sealed class AccessControlMiddleware
{
    private static readonly TimeSpan DecisionTimeout = TimeSpan.FromSeconds(3);

    private readonly RequestDelegate _next;
    private readonly ILogger<AccessControlMiddleware> _logger;
    private readonly TimeSpan _auditTimeout;
    private readonly bool _validOptions;

    public AccessControlMiddleware(
        RequestDelegate next,
        ILogger<AccessControlMiddleware> logger,
        AccessDecisionOptions options)
    {
        _next = next;
        _logger = logger;
        _validOptions = options.Validate().Error is null;
        _auditTimeout = AccessDecisionOptions.IsValidDelay(options.AuditTimeout)
            ? options.AuditTimeout
            : new AccessDecisionOptions().AuditTimeout;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IAccessDecision decider,
        IAccessSubjectProvider subjectProvider,
        IAccessAuditWriter auditWriter)
    {
        var endpoint = context.GetEndpoint();

        if (endpoint is null)
        {
            await _next(context);
            return;
        }

        var requirements = endpoint.Metadata.GetOrderedMetadata<IAccessRequirementMetadata>();
        var requirement = requirements.Count == 1 ? requirements[0] : null;
#pragma warning disable CS0618 // The middleware intentionally continues rejecting legacy markers during migration.
        var isPublic = endpoint.Metadata.GetMetadata<PublicEndpointMetadata>() is not null
                       || endpoint.Metadata.GetMetadata<AllowPublicAttribute>() is not null;
        var delegated = endpoint.Metadata.GetMetadata<DelegatedAuthorizationAttribute>() is not null;
#pragma warning restore CS0618

        var correlationId = context.TraceIdentifier;
        if (requirement is null || isPublic || delegated)
        {
            _logger.LogWarning(
                "Access denied for endpoint {Endpoint}: {Reason}. Replace legacy/public authorization metadata with exactly one RequireAccess action and a registered policy. CorrelationId: {CorrelationId}",
                endpoint.DisplayName,
                requirement is null ? "missing-or-ambiguous-requirement" : "legacy-or-public-metadata",
                correlationId);
            await AuditMiddlewareDenialAsync(
                auditWriter,
                new AccessRequest(null, requirement?.Action ?? string.Empty, null, correlationId),
                AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
            await WriteDenialAsync(context, unauthenticated: false, correlationId);
            return;
        }

        var resolution = await AccessOperation.RunAsync(
            token => subjectProvider.GetSubjectResultAsync(context, token), DecisionTimeout, context.RequestAborted);
        if (resolution.Error?.Code == AccessErrorCode.Cancelled)
        {
            await WriteDenialAsync(context, unauthenticated: false, correlationId);
            return;
        }

        if (resolution.Error is not null || resolution.Value is null || resolution.Value.Error is not null)
        {
            _logger.LogError("Subject resolution failed. CorrelationId: {CorrelationId}", correlationId);
            await AuditMiddlewareDenialAsync(auditWriter,
                new AccessRequest(null, requirement.Action, null, correlationId),
                AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
            await WriteDenialAsync(context, unauthenticated: false, correlationId);
            return;
        }

        var subject = resolution.Value.Value;
        var unauthenticatedSubject = subject is null;

        if (!_validOptions || AccessMetadataRules.Validate(requirement).Error is not null)
        {
            _logger.LogError(
                "Invalid Access configuration for endpoint {Endpoint}. CorrelationId: {CorrelationId}",
                endpoint.DisplayName, correlationId);
            await AuditMiddlewareDenialAsync(
                auditWriter,
                new AccessRequest(subject, requirement.Action, null, correlationId),
                AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
            await WriteDenialAsync(context, unauthenticatedSubject, correlationId);
            return;
        }

        ResourceRef? resource = null;

        if (requirement.ResourceType is not null)
        {
            if (!context.Request.RouteValues.TryGetValue(requirement.IdRouteParam!, out var rawId)
                || !AccessMetadataRules.TryNormalizeResourceId(
                       rawId is Guid guid ? guid.ToString("D") : rawId as string,
                       out var resourceId))
            {
                await AuditMiddlewareDenialAsync(
                    auditWriter,
                    new AccessRequest(subject, requirement.Action, null, correlationId),
                    AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
                await WriteDenialAsync(context, unauthenticatedSubject, correlationId);
                return;
            }

            resource = new ResourceRef(requirement.ResourceType, resourceId);
        }

        var request = new AccessRequest(subject, requirement.Action, resource, correlationId);
        using var decisionCancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        decisionCancellation.CancelAfter(DecisionTimeout);
        // The central decider completes its independently bounded audit before returning.
        var evaluation = await AccessOperation.ObserveAsync(
            () => decider.DecideAsync(request, decisionCancellation.Token), context.RequestAborted);

        if (evaluation.Error is { } error)
        {
            if (error.Code != AccessErrorCode.Cancelled)
            {
                var reason = decisionCancellation.IsCancellationRequested ? AccessErrorCode.Timeout : error.Code;
                _logger.LogError("Access decision failed ({Reason}). CorrelationId: {CorrelationId}", reason, correlationId);
                await AuditMiddlewareDenialAsync(auditWriter, request,
                    AccessDecision.Deny(AccessDenialReason.PolicyError, correlationId));
            }

            await WriteDenialAsync(context, unauthenticated: false, correlationId);
            return;
        }

        var decision = evaluation.Value;
        if (decision?.Outcome != AccessOutcome.Allow || decisionCancellation.IsCancellationRequested)
        {
            if (decision?.Outcome != AccessOutcome.Deny)
            {
                await AuditMiddlewareDenialAsync(
                    auditWriter,
                    new AccessRequest(subject, requirement.Action, resource, correlationId),
                    AccessDecision.Deny(
                        AccessDenialReason.PolicyError,
                        correlationId,
                        decision?.PolicyVersion ?? "v0",
                        decision?.PolicyId));
            }

            var unauthenticated = unauthenticatedSubject
                                  || decision?.DenialReason == AccessDenialReason.Unauthenticated;

            _logger.LogInformation(
                "Access denied for endpoint {Endpoint}. CorrelationId: {CorrelationId}",
                endpoint.DisplayName, correlationId);

            await WriteDenialAsync(context, unauthenticated, correlationId);
            return;
        }

        await _next(context);
    }

    private Task AuditMiddlewareDenialAsync(
        IAccessAuditWriter auditWriter, AccessRequest request, AccessDecision decision) =>
        AccessAudit.WriteAsync(auditWriter, request, decision, _auditTimeout, _logger);

    private static async Task WriteDenialAsync(HttpContext context, bool unauthenticated, string correlationId)
    {
        try
        {
            await AccessProblemDetailsWriter.WriteAsync(context, unauthenticated, correlationId);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The HTTP response writer can observe a disconnect after the precheck.
        }
    }
}
