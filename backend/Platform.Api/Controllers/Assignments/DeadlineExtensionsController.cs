// ASN-06 TIM 15 (member 5: audit and API)
using Microsoft.AspNetCore.Mvc;
using Platform.Access.Domain.Enums;
using Platform.Access.Middleware;
using Platform.Api.Modules.Assignments.Commands;
using Platform.Assignments.Application;
using Platform.Assignments.Contracts;
using Platform.Assignments.Domain.Models;
using Platform.Assignments.Domain.Results;
using Platform.Assignments.Infrastructure;
using Platform.Audit.Contracts;

namespace Platform.Api.Controllers.Assignments;

/// <summary>
/// ASN-06: an authorized instructor gives one student a later deadline. Every change stays recorded.
/// <para>
/// Order: CSRF -> central Access middleware, action <c>assignment.deadline.extend</c> (401 without a valid session)
/// -> strict body (400) -> ExtendDeadlineService (assignment, IDeadlineExtensionAuthorization first, then student,
/// archive, enrollment, deadline rules, IDeadlineExtensionStore with its audit entry) -> response.
/// </para>
/// The actor is the session subject, never a body field (an <c>actorId</c> field is rejected as unknown). The course
/// comes from the stored assignment. An unknown assignment and a caller who may not extend get the same 403, and the
/// denial is audited by the use case through <see cref="AssignmentAuditWriter"/>.
/// </summary>
[Route("api/assignments")]
public sealed class DeadlineExtensionsController(
    IAccessSubjectProvider subjects,
    AssignmentRequestActor actor,
    ExtendDeadlineService extendDeadline,
    IAssignmentRepository assignments,
    IAssignmentAuditWriter audit) : ControllerBase
{
    [HttpPost("{id:guid}/deadline-extensions")]
    [RequireAccess(AssignmentCommandActions.DeadlineExtend)]
    public async Task<IActionResult> ExtendAsync([FromRoute] Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var subject = await subjects.GetSubjectAsync(HttpContext, cancellationToken);
        if (subject is not { State: AccountState.Active } || !actor.TrySet(subject.Id))
        {
            return Error(StatusCodes.Status401Unauthorized, AssignmentCommandErrorCodes.Unauthenticated);
        }

        var body = await AssignmentCommandInput.TryReadExtendRequestAsync(Request, cancellationToken);
        if (body?.StudentId is null || !AssignmentCommandInput.TryParseDeadline(body.NewDueAtUtc, out var newDue))
        {
            return Error(StatusCodes.Status400BadRequest, AssignmentCommandErrorCodes.InvalidInput);
        }

        try
        {
            var result = await extendDeadline.ExtendDeadlineAsync(
                actor.ActorId!, id, body.StudentId, newDue, cancellationToken);

            switch (result)
            {
                case Result<StudentDeadlineOverride, ExtendDeadlineError>.Success success:
                    var extended = success.Value;

                    // The authoritative record is stored with the change by IDeadlineExtensionStore.SaveAsync; this adds
                    // the correlated line to the security log.
                    await audit.TryWriteAsync(
                        new AssignmentAuditRecord(
                            AssignmentCommandActions.DeadlineExtend,
                            AuditOutcome.Success,
                            extended.AssignmentId,
                            StudentId: extended.StudentId,
                            PreviousDueAtUtc: extended.PreviousDueAtUtc,
                            NewDueAtUtc: extended.DueAtUtc),
                        CancellationToken.None);

                    return Ok(ExtendDeadlineResponse.From(extended));

                case Result<StudentDeadlineOverride, ExtendDeadlineError>.Failure failure:
                    // Every expected failure is already audited by the use case.
                    return MapError(failure.Error);

                default:
                    return Error(StatusCodes.Status503ServiceUnavailable, AssignmentCommandErrorCodes.ServiceUnavailable);
            }
        }
        catch (Exception exception) when (exception is AssignmentPortUnavailableException
                                               or AssignmentStorageUnavailableException)
        {
            // A port that is not connected throws before the use case can audit anything.
            await audit.TryWriteAsync(
                new AssignmentAuditRecord(
                    AssignmentCommandActions.DeadlineExtend,
                    AuditOutcome.Failure,
                    id,
                    CourseId: await CourseOfAsync(id),
                    ReasonCode: AssignmentAuditReasonCodes.StorageUnavailable),
                CancellationToken.None);
            return Error(StatusCodes.Status503ServiceUnavailable, AssignmentCommandErrorCodes.ServiceUnavailable);
        }
    }

    private ObjectResult MapError(ExtendDeadlineError error) => error switch
    {
        ExtendDeadlineError.Forbidden => Error(StatusCodes.Status403Forbidden, AssignmentCommandErrorCodes.AccessDenied),
        ExtendDeadlineError.InvalidDeadline => Error(StatusCodes.Status400BadRequest, AssignmentCommandErrorCodes.InvalidDeadline),
        ExtendDeadlineError.InvalidStudent => Error(StatusCodes.Status400BadRequest, AssignmentCommandErrorCodes.InvalidStudent),
        ExtendDeadlineError.Archived or ExtendDeadlineError.NotEnrolled or ExtendDeadlineError.Conflict
            => Error(StatusCodes.Status409Conflict, AssignmentCommandErrorCodes.ExtensionRejected),
        _ => Error(StatusCodes.Status503ServiceUnavailable, AssignmentCommandErrorCodes.ServiceUnavailable)
    };

    // The platform course of the stored assignment, only for the audit record; never from the request.
    private async Task<string?> CourseOfAsync(Guid assignmentId)
    {
        try
        {
            return (await assignments.GetByIdAsync(assignmentId, CancellationToken.None))?.CourseId;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private ObjectResult Error(int status, string code) =>
        StatusCode(status, new AssignmentCommandError(code));
}
