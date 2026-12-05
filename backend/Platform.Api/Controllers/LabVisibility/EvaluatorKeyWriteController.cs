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
    // 4 MiB ostavlja rezervu za kompletne kljuceve sa dugim UTF-8 odgovorima, ukljucujuci cirilicu.
    [RequestSizeLimit(4 * 1024 * 1024)]
    public async Task<IActionResult> Put(Guid id, [FromBody] EvaluatorKeyWriteRequest? request, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
            return LabVisibilityHttpMapper.EvaluatorKeyWrite(
                new SaveEvaluatorKeyResult(SaveEvaluatorKeyOutcome.Unauthenticated));

        if (request?.Answers is null)
            return LabVisibilityHttpMapper.EvaluatorKeyWrite(
                new SaveEvaluatorKeyResult(
                    SaveEvaluatorKeyOutcome.Invalid,
                    SaveEvaluatorKeyErrors.MissingTask));

        var command = new SaveEvaluatorKeyCommand(id, request.Answers);

        var result = await saveEvaluatorKey.ExecuteAsync(command, subject, HttpContext.TraceIdentifier, cancellationToken);

        return LabVisibilityHttpMapper.EvaluatorKeyWrite(result);
    }
}

public sealed class EvaluatorKeyWriteRequest
{
    public List<EvaluatorKeyAnswerInput>? Answers { get; set; }

    public override string ToString() =>
        "EvaluatorKeyWriteRequest { Answers = [REDACTED] }";
}
