using Platform.Access.Domain.Enums;

using Platform.Access.Application.Rules;
using Platform.Access.Domain.Models;

namespace Platform.Access.Tests.Rules;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class ContextualRuleIdsTests
{
    private sealed class TrueCondition : ICondition<EvaluationSnapshot>
    {
        public Tri Evaluate(EvaluationSnapshot context) => Tri.True;
    }

    private static RuleSet<EvaluationSnapshot> CreateRules(string id) =>
        RuleSet<EvaluationSnapshot>.Create(
        [
            Rule<EvaluationSnapshot>.Create(id, new TrueCondition()).RequireValue()
        ]).RequireValue();

    [Test]
    public void ACC08_ContextualRule_WithRulePrefix_IsValid()
    {
        Assert.That(ContextualRuleIds.Validate(
                CreateRules("rule.assignment.active")).Error, Is.Null);
    }

    [Test]
    public void ACC08_ContextualRule_WithoutPrefix_IsRejected()
    {
        Assert.That(ContextualRuleIds.Validate(
                CreateRules("assignment.active")).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [TestCase("resource.present")]
    [TestCase("membership.active")]
    [TestCase("resource.course")]
    [TestCase("relation.allowed")]
    public void ACC08_ContextualRule_CannotUseGuardId(string id)
    {
        // Guard ID ne može da prođe ni bez prefiksa.
        Assert.That(ContextualRuleIds.Validate(CreateRules(id)).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }
}
