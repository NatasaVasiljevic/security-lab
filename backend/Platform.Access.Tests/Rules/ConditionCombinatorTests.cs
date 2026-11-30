using Platform.Access.Domain.Enums;
using Platform.Access.Application.Rules;
using Platform.Access.Application.Services;
using Platform.Access.Tests.Support;
using static Platform.Access.Tests.Support.RuleTestData;

namespace Platform.Access.Tests.Rules;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public class ConditionCombinatorTests
{
    [Test]
    public void ACC08_AllOf_AllTrue_IsTrue() =>
        Assert.That(Conditions.AllOf(True(), True()).RequireValue().Evaluate(0), Is.EqualTo(Tri.True));

    [Test]
    public void ACC08_AllOf_OneFalseWinsOverUnknown() =>
        Assert.That(Conditions.AllOf(Unknown(), False(), True()).RequireValue().Evaluate(0), Is.EqualTo(Tri.False));

    [Test]
    public void ACC08_AllOf_UnknownWithoutFalse_IsUnknown() =>
        Assert.That(Conditions.AllOf(True(), Unknown()).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));

    [Test]
    public void ACC08_AnyOf_OneTrueWinsOverUnknown() =>
        Assert.That(Conditions.AnyOf(Unknown(), True(), False()).RequireValue().Evaluate(0), Is.EqualTo(Tri.True));

    [Test]
    public void ACC08_AnyOf_AllFalse_IsFalse() =>
        Assert.That(Conditions.AnyOf(False(), False()).RequireValue().Evaluate(0), Is.EqualTo(Tri.False));

    [Test]
    public void ACC08_AnyOf_UnknownWithoutTrue_IsUnknown() =>
        Assert.That(Conditions.AnyOf(False(), Unknown()).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));

    [Test]
    public void ACC08_Not_UnknownStaysUnknown() =>
        Assert.That(Conditions.Not(Unknown()).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));

    [Test]
    public void ACC08_ChildReturningUndefinedValue_IsTreatedAsUnknown()
    {
        var bad = Of((Tri)99);

        Assert.That(Conditions.AllOf(True(), bad).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));
        Assert.That(Conditions.AnyOf(False(), bad).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));
        Assert.That(Conditions.Not(bad).RequireValue().Evaluate(0), Is.EqualTo(Tri.Unknown));
    }

    [Test]
    public void ACC08_EmptyAllOfAndAnyOf_RejectedAtConstruction()
    {
        Assert.That(AllOfCondition<int>.Create([]).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(AnyOfCondition<int>.Create([]).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC08_NullArgumentsAndNullChildren_Rejected()
    {
        Assert.That(AllOfCondition<int>.Create(null!).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(NotCondition<int>.Create(null!).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
        Assert.That(AnyOfCondition<int>.Create(new ICondition<int>[] { True(), null! }).Error?.Code, Is.EqualTo(AccessErrorCode.InvalidConfiguration));
    }

    [Test]
    public void ACC08_Combinators_ExposeChildrenForLimitChecks()
    {
        var leaf = True();

        Assert.That(leaf.Children.Count, Is.EqualTo(0));
        Assert.That(Conditions.AllOf(leaf, True()).RequireValue().Children.Count, Is.EqualTo(2));
        Assert.That(Conditions.Not(leaf).RequireValue().Children.Count, Is.EqualTo(1));
    }

    [Test]
    public void ACC08_CallerCannotMutateChildrenAfterConstruction()
    {
        var array = new[] { True(), True() };
        var condition = AllOfCondition<int>.Create(array).RequireValue();

        array[0] = False(); // izmena izvornog niza posle konstrukcije

        Assert.That(condition.Evaluate(0), Is.EqualTo(Tri.True));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ACC08_CombinatorPublicChildrenRejectReplacement(bool allOf)
    {
        var condition = allOf
            ? Conditions.AllOf(True()).RequireValue()
            : Conditions.AnyOf(True()).RequireValue();
        var children = (IList<ICondition<int>>)condition.Children;

        Assert.That(() => { children[0] = False(); }, Throws.TypeOf<NotSupportedException>());
        Assert.That(condition.Evaluate(0), Is.EqualTo(Tri.True));
    }
}
