using Platform.Access.Application.Rules;
using Platform.Access.Application.Services;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;
using Platform.Access.Tests.Support;

namespace Platform.Access.Tests.Rules;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public class SnapshotConditionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static EvaluationSnapshot Snapshot(
        IDictionary<string, AttributeValue>? attributes = null,
        string? status = null,
        DateTimeOffset? now = null,
        bool withResource = true)
    {
        var builder = EvaluationSnapshotBuilder.Default().WithNow(now ?? Now);
        if (withResource)
        {
            builder.WithResource(new ResourceDescriptor(
                "attempt", "r-1", Guid.NewGuid(), Guid.NewGuid(), status,
                new Dictionary<string, AttributeValue>(attributes ?? new Dictionary<string, AttributeValue>())));
        }

        return builder.Build();
    }

    private static Dictionary<string, AttributeValue> Attrs(params (string Name, object? Value)[] items) =>
        items.ToDictionary(
            item => item.Name,
            item => item.Value is null ? AttributeValue.Missing : AttributeValue.Of(item.Value));

    // ---------- AttrEquals ----------

    [Test]
    public void ACC08_AttrEquals_MatchTrue_DifferentFalse()
    {
        var snapshot = Snapshot(Attrs(("Active", true), ("Kind", "exam")));

        Assert.That(SnapshotConditions.AttrEquals("Active", true).RequireValue().Evaluate(snapshot), Is.EqualTo(Tri.True));
        Assert.That(SnapshotConditions.AttrEquals("Active", false).RequireValue().Evaluate(snapshot), Is.EqualTo(Tri.False));
        Assert.That(SnapshotConditions.AttrEquals("Kind", "exam").RequireValue().Evaluate(snapshot), Is.EqualTo(Tri.True));
        Assert.That(SnapshotConditions.AttrEquals("Kind", "Exam").RequireValue().Evaluate(snapshot), Is.EqualTo(Tri.False));
    }

    [Test]
    public void ACC08_AttrEquals_MissingEverywhere_IsUnknownNeverFalse()
    {
        var absentKey = Snapshot(Attrs(("Other", 1)));
        var notPresent = Snapshot(new Dictionary<string, AttributeValue> { ["Active"] = AttributeValue.Missing });
        var presentButNull = Snapshot(new Dictionary<string, AttributeValue> { ["Active"] = new(true, null) });
        var noResource = Snapshot(withResource: false);
        var condition = SnapshotConditions.AttrEquals("Active", true).RequireValue();

        Assert.That(condition.Evaluate(absentKey), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(notPresent), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(presentButNull), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(noResource), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_AttrEquals_WrongTypeInSource_IsUnknownNotFalse() =>
        Assert.That(
            SnapshotConditions.AttrEquals("Count", 5).RequireValue().Evaluate(Snapshot(Attrs(("Count", "5")))),
            Is.EqualTo(Tri.Unknown));

    public static IEnumerable<string> InvalidAttributeNames() =>
        ["", " ", "1abc", "has space", "a\nb", "a\0b", "ａｂｃ", new string('a', 65)];

    [TestCaseSource(nameof(InvalidAttributeNames))]
    public void ACC08_InvalidAttributeName_RejectedAtConstruction(string name)
    {
        Assert.That(SnapshotConditions.AttrEquals(name, 1).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttributePresent(name).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.NowBefore(name).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.NowAtOrBefore(name).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC08_NullOrUnsupportedConstant_RejectedAtConstruction()
    {
        Assert.That(SnapshotConditions.AttrEquals("A", null!).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttrEquals("A", 1.5).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttrEquals("A", new object()).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    // ---------- AttrIn / StatusIn ----------

    [Test]
    public void ACC08_AttrIn_MemberTrue_NonMemberFalse_MissingUnknown()
    {
        var condition = SnapshotConditions.AttrIn("Kind", "exam", "quiz").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(Attrs(("Kind", "quiz")))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("Kind", "lab")))), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(Attrs())), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_AttrIn_EmptyOrTooManyOrBadValues_Rejected()
    {
        Assert.That(SnapshotConditions.AttrIn("Kind").Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttrIn("Kind", Enumerable.Range(0, 65).Cast<object>().ToArray()).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttrIn("Kind", new object?[] { "a", null }).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.AttrIn("Kind", Enumerable.Range(0, 64).Cast<object>().ToArray()).Error, Is.Null);
    }

    [Test]
    public void ACC08_StatusIn_Whitelist_IsOrdinalAndCaseSensitive()
    {
        var condition = SnapshotConditions.StatusIn("InProgress").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(status: "InProgress")), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(status: "Submitted")), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(status: "inprogress")), Is.EqualTo(Tri.False));
    }

    [Test]
    public void ACC08_StatusIn_MissingStatusOrResource_IsUnknown()
    {
        var condition = SnapshotConditions.StatusIn("InProgress").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(status: null)), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(Snapshot(withResource: false)), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_StatusIn_EmptyListOrBlankStatus_Rejected()
    {
        Assert.That(SnapshotConditions.StatusIn().Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.StatusIn("InProgress", "").Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(SnapshotConditions.StatusIn("InProgress", null!).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    // ---------- AttributePresent ----------

    [Test]
    public void ACC08_AttributePresent_PresentTrue_AbsentFalse_NoResourceUnknown()
    {
        var condition = SnapshotConditions.AttributePresent("Hold").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(Attrs(("Hold", "yes")))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(Attrs())), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(new Dictionary<string, AttributeValue> { ["Hold"] = AttributeValue.Missing })),
            Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(new Dictionary<string, AttributeValue> { ["Hold"] = new(true, null) })),
            Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(withResource: false)), Is.EqualTo(Tri.Unknown));
    }

    // ---------- Vreme: NowBefore / NowAfter ----------

    [Test]
    public void ACC08_NowBefore_BoundaryMinusPlusOneSecond()
    {
        var deadline = Attrs(("Deadline", Now));
        var condition = SnapshotConditions.NowBefore("Deadline").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now.AddSeconds(-1))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now)), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now.AddSeconds(1))), Is.EqualTo(Tri.False));
    }

    [Test]
    public void ACC08_NowAtOrBefore_AllowsAtDeadlineOnly()
    {
        var deadline = Attrs(("Deadline", Now));
        var condition = SnapshotConditions.NowAtOrBefore("Deadline").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now.AddSeconds(-1))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now)), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(deadline, now: Now.AddSeconds(1))), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(Attrs())), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_NowAfter_IsInclusiveComplementOfNowBefore()
    {
        var deadline = Attrs(("Deadline", Now));
        var after = SnapshotConditions.NowAfter("Deadline").RequireValue();
        var before = SnapshotConditions.NowBefore("Deadline").RequireValue();

        foreach (var offset in new[] { -1, 0, 1 })
        {
            var snapshot = Snapshot(deadline, now: Now.AddSeconds(offset));
            Assert.That(after.Evaluate(snapshot), Is.EqualTo(TriLogic.Not(before.Evaluate(snapshot))), $"offset {offset}");
        }

        Assert.That(after.Evaluate(Snapshot(deadline, now: Now)), Is.EqualTo(Tri.True));
    }

    [Test]
    public void ACC08_NowConditions_MissingOrNonTimeAttribute_AreUnknown()
    {
        foreach (var condition in new[]
                 {
                     SnapshotConditions.NowBefore("Deadline").RequireValue(),
                     SnapshotConditions.NowAtOrBefore("Deadline").RequireValue(),
                     SnapshotConditions.NowAfter("Deadline").RequireValue()
                 })
        {
            Assert.That(condition.Evaluate(Snapshot(Attrs())), Is.EqualTo(Tri.Unknown));
            Assert.That(condition.Evaluate(Snapshot(Attrs(("Deadline", "2026-11-20")))), Is.EqualTo(Tri.Unknown));
            Assert.That(condition.Evaluate(Snapshot(Attrs(("Deadline", 5)))), Is.EqualTo(Tri.Unknown));
            Assert.That(condition.Evaluate(Snapshot(withResource: false)), Is.EqualTo(Tri.Unknown));
        }
    }

    [Test]
    public void ACC08_NowConditions_UseSnapshotClockNotAttributeOffset()
    {
        var instant = Now.ToOffset(TimeSpan.FromHours(5));

        Assert.That(
            SnapshotConditions.NowBefore("Deadline").RequireValue().Evaluate(Snapshot(Attrs(("Deadline", instant)), now: Now)),
            Is.EqualTo(Tri.False));
    }

    // ---------- LessThan ----------

    [Test]
    public void ACC08_LessThan_BetweenAttributes_StrictAndFailClosed()
    {
        var condition = SnapshotConditions.LessThan("AttemptsUsed", "MaxAttempts").RequireValue();

        Assert.That(condition.Evaluate(Snapshot(Attrs(("AttemptsUsed", 2), ("MaxAttempts", 3)))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("AttemptsUsed", 3), ("MaxAttempts", 3)))), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("AttemptsUsed", 4), ("MaxAttempts", 3)))), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("AttemptsUsed", 2)))), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("MaxAttempts", 3)))), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("AttemptsUsed", "2"), ("MaxAttempts", 3)))), Is.EqualTo(Tri.Unknown));
        Assert.That(condition.Evaluate(Snapshot(withResource: false)), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_LessThan_AgainstConstant()
    {
        var condition = SnapshotConditions.LessThanValue("Score", 10).RequireValue();

        Assert.That(condition.Evaluate(Snapshot(Attrs(("Score", 9L)))), Is.EqualTo(Tri.True));
        Assert.That(condition.Evaluate(Snapshot(Attrs(("Score", 10)))), Is.EqualTo(Tri.False));
        Assert.That(condition.Evaluate(Snapshot(Attrs())), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_LessThan_UnorderedConstant_RejectedAtConstruction() =>
        Assert.That(SnapshotConditions.LessThanValue("Score", "ten").Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));

    // ---------- Sastavljeno pravilo (ilustracija; nije skup pravila nijedne akcije) ----------

    private static RuleSet<EvaluationSnapshot> StartStyleRules() => RuleSet<EvaluationSnapshot>.Create(
        [
            Rule<EvaluationSnapshot>.Create("r-deadline", SnapshotConditions.NowBefore("Deadline").RequireValue()).RequireValue(),
            Rule<EvaluationSnapshot>.Create("r-attempts", SnapshotConditions.LessThan("AttemptsUsed", "MaxAttempts").RequireValue()).RequireValue(),
            Rule<EvaluationSnapshot>.Create("r-assignment", SnapshotConditions.AttrEquals("AssignmentActive", true).RequireValue()).RequireValue(),
        ],
        [
            Rule<EvaluationSnapshot>.Create("p-archived", SnapshotConditions.AttrEquals("CourseArchived", true).RequireValue()).RequireValue(),
        ]).RequireValue();

    private static Dictionary<string, AttributeValue> OpenAttempt(Action<Dictionary<string, AttributeValue>>? change = null)
    {
        var attributes = Attrs(
            ("Deadline", Now.AddHours(1)), ("AttemptsUsed", 1), ("MaxAttempts", 3),
            ("AssignmentActive", true), ("CourseArchived", false));
        change?.Invoke(attributes);
        return attributes;
    }

    [Test]
    public void ACC08_ComposedRules_AllConditionsMet_Permit() =>
        Assert.That(StartStyleRules().Evaluate(Snapshot(OpenAttempt())).IsPermit, Is.True);

    [Test]
    public void ACC08_ComposedRules_DeadlineReached_DeniedAsContextMismatch()
    {
        var result = StartStyleRules().Evaluate(Snapshot(OpenAttempt(a => a["Deadline"] = AttributeValue.Of(Now)), now: Now));

        Assert.That(result.Outcome, Is.EqualTo(PolicyOutcome.Deny));
        Assert.That(result.DenialReason, Is.EqualTo(AccessDenialReason.ContextMismatch));
        Assert.That(result.RuleId, Is.EqualTo("r-deadline"));
    }

    [Test]
    public void ACC08_ComposedRules_ArchivedCourse_ProhibitionDenies()
    {
        var result = StartStyleRules().Evaluate(Snapshot(OpenAttempt(a => a["CourseArchived"] = AttributeValue.Of(true))));

        Assert.That(result.Failure, Is.EqualTo(RuleFailure.ProhibitionTriggered));
        Assert.That(result.RuleId, Is.EqualTo("p-archived"));
    }

    [Test]
    public void ACC08_ComposedRules_MissingRequirementAttribute_IndeterminateAsMissingAttribute()
    {
        var result = StartStyleRules().Evaluate(Snapshot(OpenAttempt(a => a.Remove("MaxAttempts"))));

        Assert.That(result.Outcome, Is.EqualTo(PolicyOutcome.Indeterminate));
        Assert.That(result.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
    }

    [Test]
    public void ACC08_ComposedRules_MissingProhibitionAttribute_NeverPermit()
    {
        // Odsustvo atributa zabrane ne sme da znači "zabrana nije aktivna".
        var result = StartStyleRules().Evaluate(Snapshot(OpenAttempt(a => a.Remove("CourseArchived"))));

        Assert.That(result.IsPermit, Is.False);
        Assert.That(result.DenialReason, Is.EqualTo(AccessDenialReason.MissingAttribute));
    }

    [Test]
    public void ACC08_ComposedRules_NoResource_NeverPermit()
    {
        var result = StartStyleRules().Evaluate(Snapshot(withResource: false));

        Assert.That(result.IsPermit, Is.False);
        Assert.That(result.Outcome, Is.EqualTo(PolicyOutcome.Indeterminate));
    }

    [Test]
    public void ACC08_ComposedRules_SameSnapshot_SameDecision()
    {
        var snapshot = Snapshot(OpenAttempt());
        var rules = StartStyleRules();

        Assert.That(rules.Evaluate(snapshot), Is.EqualTo(rules.Evaluate(snapshot)));
    }
}
