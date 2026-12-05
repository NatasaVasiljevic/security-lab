using Microsoft.AspNetCore.Mvc;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Security.LabAccess;
using Platform.Prerequisites.Application;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.Access.Middleware;

namespace Platform.Api.Controllers;

[ApiController]
[Route("api/laboratories/{laboratoryId:guid}/prerequisites")]
public sealed class PrerequisitesController(
    IPrerequisiteRepository repository,
    Platform.Access.Contracts.IAccessDecision accessDecision,
    LabCaller labCaller,
    ILaboratoryRepository laboratories) : ControllerBase
{
    [HttpGet]
    [RequireAccess(PrerequisiteActions.Read, ResourceType = "laboratory", IdRouteParam = "laboratoryId")]
    public Task<IActionResult> Get(Guid laboratoryId, CancellationToken cancellationToken)
        => ExecuteAsync(() => GetCoreAsync(laboratoryId, cancellationToken), cancellationToken);

    private async Task<IActionResult> GetCoreAsync(
    Guid laboratoryId,
    CancellationToken cancellationToken)
    {
        if (laboratoryId == Guid.Empty)
            return BadRequest(new { code = "invalid_laboratory_id" });

        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
        {
            return StatusCode(403, new { code = "forbidden" });
        }

        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                subject,
                PrerequisiteActions.Read,
                new ResourceRef("laboratory", laboratoryId.ToString()),
                HttpContext.TraceIdentifier),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return StatusCode(403, new { code = "forbidden" });
        }

        var prerequisites = await repository.GetForLaboratoryAsync(
            laboratoryId, cancellationToken);

        if (!prerequisites.IsSuccess)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        return Ok(prerequisites.Value!.Select(p => p.RequiredLaboratoryId));

    }

    [HttpPost]
    [RequireAccess(PrerequisiteActions.Add, ResourceType = "laboratory", IdRouteParam = "laboratoryId")]
    public Task<IActionResult> Add(Guid laboratoryId, [FromBody] AddPrerequisiteRequest request,
        CancellationToken cancellationToken)
        => ExecuteAsync(() => AddCoreAsync(laboratoryId, request, cancellationToken), cancellationToken);

    private async Task<IActionResult> AddCoreAsync(
    Guid laboratoryId,
    AddPrerequisiteRequest request,
    CancellationToken cancellationToken)
    {
        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
        {
            return StatusCode(403, new { code = "forbidden" });
        }
        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                subject,
                PrerequisiteActions.Add,
                new ResourceRef("laboratory", laboratoryId.ToString()),
                HttpContext.TraceIdentifier),
        cancellationToken);
        if (decision.Outcome != AccessOutcome.Allow)
        {
            return StatusCode(403, new { code = "forbidden" });
        }
        if (laboratoryId == Guid.Empty ||
            request.RequiredLaboratoryId == Guid.Empty ||
            laboratoryId == request.RequiredLaboratoryId)
        {
            return BadRequest(new { code = "invalid_prerequisite" });
        }

        var creationResult = LabPrerequisite.Create(
            laboratoryId,
            request.RequiredLaboratoryId);

        if (!creationResult.IsSuccess)
        {
            return BadRequest(new { code = "invalid_prerequisite" });
        }

        var prerequisite = creationResult.Value!;

        var requiredLaboratory = await laboratories.GetByIdAsync(
            prerequisite.RequiredLaboratoryId,
            cancellationToken);

        if (requiredLaboratory is null)
        {
            return NotFound(new
            {
                code = "prerequisite_laboratory_not_found"
            });
        }

        var result = await repository.AddAsync(
            prerequisite, cancellationToken);

        if (!result.IsSuccess)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        return result.Value switch
        {
            AddPrerequisiteResult.Added =>
                StatusCode(201, new
                {
                    prerequisite.LaboratoryId,
                    prerequisite.RequiredLaboratoryId
                }),

            AddPrerequisiteResult.Duplicate =>
                Conflict(new { code = "duplicate_prerequisite" }),

            AddPrerequisiteResult.WouldCreateCycle =>
                Conflict(new { code = "prerequisite_cycle" }),

            _ => StatusCode(500)
        };
    }

    [HttpDelete("{requiredLaboratoryId:guid}")]
    [RequireAccess(PrerequisiteActions.Remove, ResourceType = "laboratory", IdRouteParam = "laboratoryId")]
    public Task<IActionResult> Remove(Guid laboratoryId, Guid requiredLaboratoryId,
        CancellationToken cancellationToken)
        => ExecuteAsync(() => RemoveCoreAsync(laboratoryId, requiredLaboratoryId, cancellationToken), cancellationToken);

    private async Task<IActionResult> RemoveCoreAsync(
    Guid laboratoryId,
    Guid requiredLaboratoryId,
    CancellationToken cancellationToken)
    {
        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
        {
            return StatusCode(403, new { code = "forbidden" });
        }

        var decision = await accessDecision.DecideAsync(
            new AccessRequest(
                subject,
                PrerequisiteActions.Remove,
                new ResourceRef("laboratory", laboratoryId.ToString()),
                HttpContext.TraceIdentifier),
            cancellationToken);

        if (decision.Outcome != AccessOutcome.Allow)
        {
            return StatusCode(403, new { code = "forbidden" });
        }

        if (laboratoryId == Guid.Empty ||
            requiredLaboratoryId == Guid.Empty ||
            laboratoryId == requiredLaboratoryId)
        {
            return BadRequest(new
            {
                code = "invalid_prerequisite"
            });
        }

        var creationResult = LabPrerequisite.Create(
            laboratoryId,
            requiredLaboratoryId);

        if (!creationResult.IsSuccess)
        {
            return BadRequest(new { code = "invalid_prerequisite" });
        }

        var prerequisite = creationResult.Value!;

        var result = await repository.RemoveAsync(
            prerequisite,
            cancellationToken);

        if (!result.IsSuccess)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        return NoContent();

    }

    private Task<IActionResult> ExecuteAsync(Func<Task<IActionResult>> operation, CancellationToken ct)
        => LaboratoryStorageOperation.RunAsync(operation,
            () => StatusCode(503, new { code = "prerequisite_storage_unavailable" }),
            () => StatusCode(499), ct);

    public sealed record AddPrerequisiteRequest(Guid RequiredLaboratoryId);
}
