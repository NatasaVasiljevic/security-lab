using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Platform.Api.Controllers.LabVisibility;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Application.Preview;
using Platform.LabVisibility.Application.StudentView;

namespace Platform.Tests.LabVisibility;

[TestFixture]
public sealed class LabVisibilityHttpMapperTests
{
    [Test]
    public void StudentView_WithAvailableView_Returns200AndSamePayload()
    {
        var view = new StudentLabView(
            Guid.NewGuid(), "Naslov", "Cilj", Array.Empty<StudentTaskView>());

        var result = LabVisibilityHttpMapper.StudentView(true, view);

        Assert.That(result, Is.TypeOf<OkObjectResult>());
        Assert.That(((OkObjectResult)result).Value, Is.SameAs(view));
    }

    [Test]
    public void StudentView_WithoutIdentity_Returns401()
    {
        var result = LabVisibilityHttpMapper.StudentView(false, null);

        Assert.That(result, Is.TypeOf<UnauthorizedResult>());
    }

    [Test]
    public void StudentView_WithoutAvailableView_Returns404()
    {
        var result = LabVisibilityHttpMapper.StudentView(true, null);

        Assert.That(result, Is.TypeOf<NotFoundResult>());
    }

    [Test]
    public void Preview_Success_Returns200AndSamePayload()
    {
        var view = new StudentLabView(
            Guid.NewGuid(), "Naslov", "Cilj", Array.Empty<StudentTaskView>());
        var preview = new LabPreview(true, "Draft", view);

        var result = LabVisibilityHttpMapper.Preview(
            new PreviewResult(PreviewOutcome.Ok, preview));

        Assert.That(result, Is.TypeOf<OkObjectResult>());
        Assert.That(((OkObjectResult)result).Value, Is.SameAs(preview));
    }

    [TestCase(PreviewOutcome.Unauthenticated, 401, "unauthenticated")]
    [TestCase(PreviewOutcome.NotFound, 404, "lab_not_available")]
    public void Preview_FailureMapsToExpectedHttpResponse(
        PreviewOutcome outcome, int status, string code)
    {
        var result = LabVisibilityHttpMapper.Preview(
            new PreviewResult(outcome, null));

        AssertError(result, status, code);
    }

    [Test]
    public void EvaluatorKeyWrite_SavedReturns204WithoutBody()
    {
        var result = LabVisibilityHttpMapper.EvaluatorKeyWrite(
            new SaveEvaluatorKeyResult(SaveEvaluatorKeyOutcome.Saved));

        Assert.That(result, Is.TypeOf<NoContentResult>());
    }

    [TestCase(SaveEvaluatorKeyOutcome.Unauthenticated, 401, "unauthenticated")]
    [TestCase(SaveEvaluatorKeyOutcome.NotFound, 404, "lab_not_available")]
    [TestCase(SaveEvaluatorKeyOutcome.Published, 409, "lab.published")]
    public void EvaluatorKeyWrite_FailureMapsToExpectedHttpResponse(
        SaveEvaluatorKeyOutcome outcome, int status, string code)
    {
        var result = LabVisibilityHttpMapper.EvaluatorKeyWrite(
            new SaveEvaluatorKeyResult(outcome));

        AssertError(result, status, code);
    }

    [TestCase(SaveEvaluatorKeyErrors.UnknownTask)]
    [TestCase(SaveEvaluatorKeyErrors.MissingTask)]
    [TestCase(SaveEvaluatorKeyErrors.DuplicateTask)]
    [TestCase(SaveEvaluatorKeyErrors.EmptyAnswer)]
    [TestCase(SaveEvaluatorKeyErrors.AnswerTooLong)]
    public void EvaluatorKeyWrite_ValidErrorCodeIsPreserved(string code)
    {
        var result = LabVisibilityHttpMapper.EvaluatorKeyWrite(
            new SaveEvaluatorKeyResult(
                SaveEvaluatorKeyOutcome.Invalid, code));

        AssertError(result, 400, code);
    }

    [TestCase("SECRET-INTERNAL-ERROR")]
    [TestCase(null)]
    public void EvaluatorKeyWrite_UnknownErrorCodeIsNotExposed(string? code)
    {
        var result = LabVisibilityHttpMapper.EvaluatorKeyWrite(
            new SaveEvaluatorKeyResult(
                SaveEvaluatorKeyOutcome.Invalid, code));

        AssertError(result, 400, SaveEvaluatorKeyErrors.MissingTask);
    }

    private static void AssertError(
        IActionResult result, int expectedStatus, string expectedCode)
    {
        Assert.That(result, Is.InstanceOf<ObjectResult>());

        var response = (ObjectResult)result;

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(expectedStatus));

            Assert.That(
                JsonSerializer.Serialize(response.Value),
                Is.EqualTo(
                    JsonSerializer.Serialize(new { code = expectedCode })));
        });
    }
}
