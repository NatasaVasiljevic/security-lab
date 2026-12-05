using Microsoft.AspNetCore.Mvc;
using Platform.Access.Middleware;
using Platform.Api.Security.LabAccess;
using Platform.Api.Modules.Laboratories.Application;
using Platform.LabVisibility.Contracts;
using Platform.LabVisibility.Domain;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using AccountState = Platform.Access.Domain.Enums.AccountState;

namespace Platform.Api.Controllers;

[RequireAccess(LabVisibilityActions.Entry)]
[ApiController]
[Route("api/laboratories/{laboratoryId:guid}/access")]
public sealed class LabAccessController(
    IPrerequisiteAccessService accessService,
    ILabPublicContentReader contentReader,
    ICourseMembership membership,
    LabCaller labCaller) : ControllerBase
{
    [HttpGet]
    public Task<IActionResult> Get(Guid laboratoryId, CancellationToken cancellationToken)
        => LaboratoryStorageOperation.RunAsync<IActionResult>(
            () => GetCoreAsync(laboratoryId, cancellationToken),
            () => StatusCode(503, new { code = "prerequisite_storage_unavailable" }),
            () => StatusCode(499), cancellationToken);

    private async Task<IActionResult> GetCoreAsync(
        Guid laboratoryId,
        CancellationToken cancellationToken)
    {
        var subject = await labCaller.GetSubjectAsync(
            cancellationToken);

        if (subject is not { State: AccountState.Active } ||
            !Guid.TryParse(subject.Id, out var userId) ||
            userId == Guid.Empty)
        {
            return Unauthorized();
        }

        if (laboratoryId == Guid.Empty)
        {
            return BadRequest(new
            {
                code = "invalid_laboratory_id"
            });
        }

        var content = await contentReader.GetAsync(
            laboratoryId, cancellationToken);

        if (content is null)
            return NotFound();

        var role = await membership.GetRoleAsync(
            content.CourseId, userId, cancellationToken);

        if (role == CourseRole.Teacher)
            return Ok(new LabAccessResponse(
                true, Array.Empty<Guid>()));

        if (role != CourseRole.Student ||
            content.State != LabVisibilityState.Published)
            return NotFound();

        var result = await accessService.CheckAccessAsync(
            userId, laboratoryId, cancellationToken);

        if (!result.IsSuccess)
        {
            return result.Error switch
            {
                PrerequisiteAccessError.InvalidStudentId =>
                    Unauthorized(),

                PrerequisiteAccessError.InvalidLaboratoryId =>
                    BadRequest(new
                    {
                        code = "invalid_laboratory_id"
                    }),

                _ => StatusCode(503, new
                {
                    code = "prerequisite_storage_unavailable"
                })
            };
        }

        return Ok(new LabAccessResponse(
            result.IsUnlocked,
            result.MissingPrerequisites));
    }

    public sealed record LabAccessResponse(
        bool IsUnlocked,
        IReadOnlyList<Guid> MissingPrerequisites);
}
