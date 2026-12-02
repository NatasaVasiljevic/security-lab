using System.Reflection;
using NUnit.Framework;
using Platform.LabVisibility.Application.EvaluatorKeys;
using Platform.LabVisibility.Domain;

namespace Platform.Tests.LabVisibility;

// #323: tip rezultata modula. Proverava da se neuspeh prenosi bez izuzetka i bez gubljenja koda.
public class LabVisibilityResultTests
{
    private static LabVisibilityResult<int> Ok(int value) => new LabVisibilityResult<int>.Success(value);

    private static LabVisibilityResult<int> Fail(string code) => new LabVisibilityResult<int>.Failure(code);

    [Test]
    public void Match_Success_CallsOnlySuccessBranch()
    {
        var text = Ok(7).Match(value => $"ok:{value}", code => $"fail:{code}");

        Assert.That(text, Is.EqualTo("ok:7"));
    }

    [Test]
    public void Match_Failure_CallsOnlyFailureBranch()
    {
        var text = Fail(LabVisibilityErrorCodes.MissingTitle).Match(value => $"ok:{value}", code => $"fail:{code}");

        Assert.That(text, Is.EqualTo("fail:lab.missing_title"));
    }

    [Test]
    public void IsSuccess_ReflectsCase()
    {
        Assert.That(Ok(1).IsSuccess, Is.True);
        Assert.That(Fail(LabVisibilityErrorCodes.LabNotFound).IsSuccess, Is.False);
        Assert.That(LabVisibilityResult.Ok.IsSuccess, Is.True);
        Assert.That(new LabVisibilityResult.Failure(LabVisibilityErrorCodes.StateChanged).IsSuccess, Is.False);
    }

    [Test]
    public void Bind_Success_RunsNextStep()
    {
        var result = Ok(2).Bind(value => Ok(value * 10));

        Assert.That(result, Is.EqualTo(Ok(20)));
    }

    [Test]
    public void Bind_Failure_SkipsNextStepAndKeepsCode()
    {
        var called = false;

        var result = Fail(LabVisibilityErrorCodes.UnknownTask).Bind(value =>
        {
            called = true;
            return new LabVisibilityResult<string>.Success(value.ToString());
        });

        Assert.That(called, Is.False);
        Assert.That(result, Is.EqualTo(new LabVisibilityResult<string>.Failure("key.unknown_task")));
    }

    [Test]
    public void Bind_NextStepFailure_IsReturned()
    {
        var result = Ok(1).Bind(_ => Fail(LabVisibilityErrorCodes.StateChanged));

        Assert.That(result, Is.EqualTo(Fail("lab.state_changed")));
    }

    [Test]
    public void Map_TransformsOnlySuccess()
    {
        Assert.That(Ok(3).Map(value => value + 1), Is.EqualTo(Ok(4)));
        Assert.That(Fail(LabVisibilityErrorCodes.EmptyOption).Map(value => value + 1), Is.EqualTo(Fail("lab.empty_option")));
    }

    [Test]
    public void Collect_AllSuccess_ReturnsValuesInOrder()
    {
        var result = LabVisibilityResults.Collect(new[] { Ok(1), Ok(2), Ok(3) });

        var values = result.Match(list => list, _ => Array.Empty<int>());
        Assert.That(result.IsSuccess, Is.True);
        Assert.That(values, Is.EqualTo(new[] { 1, 2, 3 }));
    }

    [Test]
    public void Collect_ReturnsFirstFailureAndStops()
    {
        var evaluated = new List<int>();
        IEnumerable<LabVisibilityResult<int>> Items()
        {
            evaluated.Add(1);
            yield return Ok(1);
            evaluated.Add(2);
            yield return Fail(LabVisibilityErrorCodes.DuplicateTaskId);
            evaluated.Add(3);
            yield return Fail(LabVisibilityErrorCodes.MissingTaskText);
        }

        var result = LabVisibilityResults.Collect(Items());

        Assert.That(result, Is.EqualTo(new LabVisibilityResult<IReadOnlyList<int>>.Failure("lab.duplicate_task_id")));
        Assert.That(evaluated, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void Collect_Empty_IsSuccessWithEmptyList()
    {
        var result = LabVisibilityResults.Collect(Array.Empty<LabVisibilityResult<int>>());

        Assert.That(result.Match(list => list.Count, _ => -1), Is.EqualTo(0));
    }

    [Test]
    public void WithoutValue_KeepsSuccessOrCode()
    {
        Assert.That(LabVisibilityResults.WithoutValue(Ok(5)), Is.EqualTo(LabVisibilityResult.Ok));
        Assert.That(
            LabVisibilityResults.WithoutValue(Fail(LabVisibilityErrorCodes.AuditUnavailable)),
            Is.EqualTo(new LabVisibilityResult.Failure("audit.unavailable")));
    }

    [Test]
    public void NonGenericMatch_HandlesBothCases()
    {
        Assert.That(LabVisibilityResult.Ok.Match(() => "ok", code => code), Is.EqualTo("ok"));
        Assert.That(
            new LabVisibilityResult.Failure(LabVisibilityErrorCodes.MembershipUnavailable).Match(() => "ok", code => code),
            Is.EqualTo("membership.unavailable"));
    }

    [Test]
    public void ErrorCodes_AreNonEmptyAndUnique()
    {
        var codes = typeof(LabVisibilityErrorCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        Assert.That(codes, Is.Not.Empty);
        Assert.That(codes, Has.All.Matches<string>(code => !string.IsNullOrWhiteSpace(code) && code.Contains('.')));
        Assert.That(codes, Is.Unique);
    }

    // HTTP ugovor (400 telo nosi ove kodove) ne sme da se promeni pri premeštanju kodova.
    [Test]
    public void SaveEvaluatorKeyErrors_KeepContractValues()
    {
        Assert.Multiple(() =>
        {
            Assert.That(SaveEvaluatorKeyErrors.UnknownTask, Is.EqualTo("key.unknown_task"));
            Assert.That(SaveEvaluatorKeyErrors.MissingTask, Is.EqualTo("key.missing_task"));
            Assert.That(SaveEvaluatorKeyErrors.DuplicateTask, Is.EqualTo("key.duplicate_task"));
            Assert.That(SaveEvaluatorKeyErrors.EmptyAnswer, Is.EqualTo("key.empty_answer"));
            Assert.That(SaveEvaluatorKeyErrors.AnswerTooLong, Is.EqualTo("key.answer_too_long"));
        });
    }
}
