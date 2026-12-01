using Microsoft.AspNetCore.Mvc;
using Platform.Access.Contracts;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Api.Services.Identity;
using Platform.Prerequisites.Application;
using Platform.Api.Modules.Laboratories.Application;
using Platform.Prerequisites.Contracts;
using Platform.Prerequisites.Domain;
using Platform.Prerequisites.Infrastructure;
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
    public async Task<IActionResult> Get(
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


        if (repository is UnavailablePrerequisiteRepository)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        var prerequisites = await repository.GetForLaboratoryAsync(
            laboratoryId, cancellationToken);

        return Ok(prerequisites.Select(p => p.RequiredLaboratoryId));

    }

    [HttpPost]
    [RequireAccess(PrerequisiteActions.Add, ResourceType = "laboratory", IdRouteParam = "laboratoryId")]
    public async Task<IActionResult> Add(
    Guid laboratoryId,
    [FromBody] AddPrerequisiteRequest request,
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

        var prerequisite = new LabPrerequisite(
            laboratoryId,
            request.RequiredLaboratoryId);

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

        if (repository is UnavailablePrerequisiteRepository)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        var result = await repository.AddAsync(
            prerequisite, cancellationToken);


        return result switch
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
    public async Task<IActionResult> Remove(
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

        var prerequisite = new LabPrerequisite(
            laboratoryId,
            requiredLaboratoryId);

        if (repository is UnavailablePrerequisiteRepository)
        {
            return StatusCode(503, new
            {
                code = "prerequisite_storage_unavailable"
            });
        }

        await repository.RemoveAsync(
            prerequisite,
            cancellationToken);

        return NoContent();

    }

    public sealed record AddPrerequisiteRequest(Guid RequiredLaboratoryId);
}