using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Audit.Contracts;

namespace Platform.Audit.Application.CourseView;

/// <summary>
/// S-15: the protected application boundary around the unchanged S-07 query. Resolve the caller,
/// evaluate current rights, read the bounded course page, record the view, then release the page.
/// Scoped and stateless across calls. Expiry/revocation belongs to the IMembershipReader provider
/// consumed by S-08; this service never caches permissions or reads Membership tables.
/// </summary>
internal sealed partial class CourseAuditViewQueryService(
    ICourseAuditViewContextProvider contexts,
    IAccessDecision access,
    CourseAuditQueryService queries,
    ITrustedAuditWriter writer,
    ILogger<CourseAuditViewQueryService> logger) : ICourseAuditViewQueryService
{
    private const int UnavailableEventId = 6315;

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex CorrelationPattern();

    public async Task<CourseAuditViewQueryResult> QueryAsync(
        CourseAuditQuery query, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        CourseAuditViewContext? viewer;
        try
        {
            viewer = await contexts.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Infrastructure/adapter failure is not permission. Never expose its text.
            return CourseAuditViewQueryResult.Forbidden;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (viewer is { SourceFailed: true })
            return CourseAuditViewQueryResult.Forbidden;
        if (viewer?.Subject is null)
            return CourseAuditViewQueryResult.Unauthenticated;
        if (viewer.Subject.State != AccountState.Active
            || !Guid.TryParse(viewer.Subject.Id, out var actorId)
            || actorId == Guid.Empty
            || query is null || query.CourseId == Guid.Empty)
            return CourseAuditViewQueryResult.Forbidden;
        if (viewer.CorrelationId is not { } correlationId || !CorrelationPattern().IsMatch(correlationId))
            return Unavailable("context");

        AccessDecision? decision;
        try
        {
            decision = await access.DecideAsync(new AccessRequest(
                viewer.Subject,
                AccessActions.AuditEventsRead.Id,
                new ResourceRef(AccessActions.AuditEventsRead.ResourceType!, query.CourseId.ToString("D")),
                correlationId), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return CourseAuditViewQueryResult.Forbidden;
        }

        // The Access engine may turn a cancelled evaluation into Deny. Honour caller cancellation
        // before validation, SQL, or writing a view, even if the dependency returned normally.
        cancellationToken.ThrowIfCancellationRequested();
        if (decision?.Outcome != AccessOutcome.Allow)
            return decision?.DenialReason == AccessDenialReason.Unauthenticated
                ? CourseAuditViewQueryResult.Unauthenticated
                : CourseAuditViewQueryResult.Forbidden;

        CourseAuditQueryResult? result;
        try
        {
            result = await queries.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Unavailable("query");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (result?.Status == CourseAuditQueryStatus.Invalid)
            return CourseAuditViewQueryResult.Invalid(result.Errors);
        if (result?.Status != CourseAuditQueryStatus.Ok || result.Page is not { } page
            || page.CourseId != query.CourseId || page.From >= page.To
            || page.PageSize < CourseAuditQueryLimits.MinPageSize
            || page.PageSize > CourseAuditQueryLimits.MaxPageSize
            || page.Items is null || page.Items.Count > page.PageSize)
            return Unavailable("query");

        // Only the successful S-07-normalized range and catalog-approved filter values are stored.
        // ActorId/CorrelationId filters select records; they never become the viewer's identity.
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["filterFrom"] = FormatUtc(page.From),
            ["filterTo"] = FormatUtc(page.To),
            ["resultCount"] = page.Items.Count.ToString(CultureInfo.InvariantCulture)
        };
        if (!string.IsNullOrEmpty(query.Type) && AuditEventCatalog.TryGet(query.Type, out var schema))
            details["filterType"] = schema.EventType;
        if (ParseOutcome(query.Outcome) is { } outcome)
            details["filterOutcome"] = outcome;

        var draft = new AuditEventDraft(
            AuditEventTypes.AuditEventsViewed,
            AuditOutcome.Success,
            query.CourseId,
            new AuditResourceRef(AuditResourceTypes.Course, query.CourseId.ToString("D")),
            details);
        var context = new AuditContext(AuditActor.ForUser(actorId), correlationId);

        AuditWriteResult? recorded;
        try
        {
            recorded = await writer.WriteAsync(draft, context, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Unavailable("record");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return recorded is { IsRecorded: true, EventId: { } eventId } && eventId != Guid.Empty
            ? CourseAuditViewQueryResult.Ok(page)
            : Unavailable("record");
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static string? ParseOutcome(string? value) => value switch
    {
        "success" => "success",
        "denied" => "denied",
        "failure" => "failure",
        _ => null
    };

    private CourseAuditViewQueryResult Unavailable(string stage)
    {
        try
        {
            // Stage is a fixed internal constant. No raw filters, actor/course IDs or exception text.
            logger.LogError(new EventId(UnavailableEventId), "Course audit view unavailable at {Stage}.", stage);
        }
        catch (Exception)
        {
            // A failed logger must not release a page or turn this result into an unhandled error.
        }
        return CourseAuditViewQueryResult.Unavailable;
    }
}
