using Microsoft.AspNetCore.Mvc;
using Platform.Access.Middleware;
using Platform.Api.Security.LabAccess;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Contracts;

namespace Platform.Api.Controllers.LabVisibility;

[ApiController]
[Route("api/labs")]
[RequireAccess(LabVisibilityActions.Entry)]
public sealed class EvaluatorKeyWriteController(ISaveEvaluatorKey saveEvaluatorKey, LabCaller labCaller) : ControllerBase
{
    [HttpPut("{id:guid}/evaluator-key")]
    public async Task<IActionResult> Put(Guid id, [FromBody] EvaluatorKeyWriteRequest? request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
            return Unauthorized(new { code = "unauthenticated" });

        if (request?.Answers is null)
            return BadRequest(new { code = SaveEvaluatorKeyErrors.MissingTask });

        var command = new SaveEvaluatorKeyCommand(id, request.Answers);

        var result = await saveEvaluatorKey.ExecuteAsync(command, subject, HttpContext.TraceIdentifier, cancellationToken);

        return result.Outcome switch
        {
            SaveEvaluatorKeyOutcome.Saved =>
                NoContent(),

            SaveEvaluatorKeyOutcome.Unauthenticated =>
                Unauthorized(new { code = "unauthenticated" }),

            SaveEvaluatorKeyOutcome.NotFound =>
                NotFound(new { code = "lab_not_available" }),

            SaveEvaluatorKeyOutcome.Published =>
                Conflict(new { code = "lab.published" }),

            SaveEvaluatorKeyOutcome.Invalid =>
                BadRequest(new { code = SafeErrorCode(result.ErrorCode) }),

            _ => NotFound(new { code = "lab_not_available" })
        };
    }

    private static string SafeErrorCode(string? code) =>
        code switch
        {
            SaveEvaluatorKeyErrors.UnknownTask => code,
            SaveEvaluatorKeyErrors.MissingTask => code,
            SaveEvaluatorKeyErrors.DuplicateTask => code,
            SaveEvaluatorKeyErrors.EmptyAnswer => code,
            SaveEvaluatorKeyErrors.AnswerTooLong => code,
            _ => SaveEvaluatorKeyErrors.MissingTask
        };
}

public sealed class EvaluatorKeyWriteRequest
{
    public List<EvaluatorKeyAnswerInput>? Answers { get; set; }

    public override string ToString() =>
        "EvaluatorKeyWriteRequest { Answers = [REDACTED] }";
}
