using Microsoft.AspNetCore.Mvc;
using Platform.Api.Security.LabAccess;
using Platform.LabVisibility.Application.StudentView;
using Platform.Access.Middleware;
using Platform.LabVisibility.Contracts;

namespace Platform.Api.Controllers.LabVisibility;

[ApiController]
[Route("api/labs")]
// #185: middleware proverava aktivnu sesiju; GetStudentLabView zatim pita StudentViewPolicy.
[RequireAccess(LabVisibilityActions.Entry)]
public sealed class StudentLabViewController(LabCaller labCaller, IGetStudentLabView getStudentLabView) : ControllerBase
{
    [HttpGet("{id:guid}/student-view")]
    public async Task<IActionResult> Get(Guid id, CancellationToken cancellationToken)
    {
        Response.Headers.CacheControl = "no-store";

        var subject = await labCaller.GetSubjectAsync(cancellationToken);

        if (subject is null)
            return LabVisibilityHttpMapper.StudentView(false, null);

        var view = await getStudentLabView.ExecuteAsync(id, subject, HttpContext.TraceIdentifier, cancellationToken);

        return LabVisibilityHttpMapper.StudentView(true, view);
    }
}
