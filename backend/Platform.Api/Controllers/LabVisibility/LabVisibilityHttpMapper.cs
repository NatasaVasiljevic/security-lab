using Microsoft.AspNetCore.Mvc;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Application.Preview;
using Platform.LabVisibility.Application.StudentView;

namespace Platform.Api.Controllers.LabVisibility;

// Centralno HTTP mapiranje za AUT-04/AUT-07.
// Postojeci statusi i JSON ugovori ostaju nepromenjeni.
internal static class LabVisibilityHttpMapper
{
    internal static IActionResult StudentView(
        bool authenticated,
        StudentLabView? view)
    {
        if (!authenticated)
            return new UnauthorizedResult();

        return view is null
            ? new NotFoundResult()
            : new OkObjectResult(view);
    }

    internal static IActionResult Preview(PreviewResult result) =>
        result.Outcome switch
        {
            PreviewOutcome.Ok =>
                new OkObjectResult(result.Preview),

            PreviewOutcome.Unauthenticated =>
                new ObjectResult(new { code = "unauthenticated" })
                {
                    StatusCode = 401
                },

            _ => new NotFoundObjectResult(
                new { code = "lab_not_available" })
        };

    internal static IActionResult EvaluatorKeyWrite(
        SaveEvaluatorKeyResult result) =>
        result.Outcome switch
        {
            SaveEvaluatorKeyOutcome.Saved =>
                new NoContentResult(),

            SaveEvaluatorKeyOutcome.Unauthenticated =>
                new UnauthorizedObjectResult(
                    new { code = "unauthenticated" }),

            SaveEvaluatorKeyOutcome.NotFound =>
                new NotFoundObjectResult(
                    new { code = "lab_not_available" }),

            SaveEvaluatorKeyOutcome.Published =>
                new ConflictObjectResult(
                    new { code = "lab.published" }),

            SaveEvaluatorKeyOutcome.Invalid =>
                new BadRequestObjectResult(
                    new { code = SafeErrorCode(result.ErrorCode) }),

            // ADR-004: baza nije dostupna; fiksan kod, bez poruke izuzetka i bez ključa.
            SaveEvaluatorKeyOutcome.Unavailable =>
                new ObjectResult(new { code = "storage_unavailable" })
                {
                    StatusCode = StatusCodes.Status503ServiceUnavailable
                },

            _ => new NotFoundObjectResult(
                new { code = "lab_not_available" })
        };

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
