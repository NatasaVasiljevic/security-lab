using System.Collections.Frozen;
using Platform.Access.Contracts;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Enums;
using Platform.Access.Domain.Models;

namespace Platform.Access.Application.Rules;

public static class ContextualAccessRules
{
    public static IReadOnlySet<string> RequiredActions { get; } =
        new[]
        {
            AccessActions.AssignmentManage.Id,
            AccessActions.AttemptCreate.Id,
            AccessActions.AttemptSubmit.Id,
            AccessActions.AttemptReadCourse.Id,
            AccessActions.AttemptReview.Id
        }.ToFrozenSet(StringComparer.Ordinal);

    public static AccessResult<IReadOnlyDictionary<string, RuleSet<EvaluationSnapshot>>> Create()
    {
        var definitions = new Dictionary<string, AccessResult<RuleSet<EvaluationSnapshot>>>(StringComparer.Ordinal)
        {
            [AccessActions.AssignmentManage.Id] = CreateSet(
                [
                    CreateRule(
                        "rule.assignment.manage.course-active",
                        SnapshotConditions.AttrEquals(
                            ResourceAttributeKeys.CourseStatus,
                            ResourceAttributeKeys.CourseStatuses.Active))
                ]),

            // attempt.create:
            // Dostupna dodela, efektivni rok, preostali pokušaji i stanje kursa i laboratorije.
            [AccessActions.AttemptCreate.Id] = CreateSet(
                [
                    CreateRule(
                        "rule.attempt.create.assignment-active",
                        SnapshotConditions.StatusIn(
                            ResourceAttributeKeys.AssignmentStatuses.Active)),

                    CreateRule(
                        "rule.attempt.create.available",
                        SnapshotConditions.AttrEquals(
                            ResourceAttributeKeys.Availability,
                            ResourceAttributeKeys.AssignmentAvailabilities.Available)),

                    CreateRule(
                        "rule.attempt.create.deadline",
                        SnapshotConditions.CanStartWithinAssignmentDeadline()),

                    CreateRule(
                        "rule.attempt.create.attempts-remaining",
                        SnapshotConditions.AssignmentHasAttemptsRemaining()),

                    CreateRule(
                        "rule.attempt.create.course-active",
                        SnapshotConditions.AttrEquals(
                            ResourceAttributeKeys.CourseStatus,
                            ResourceAttributeKeys.CourseStatuses.Active)),

                    CreateRule(
                        "rule.attempt.create.laboratory-not-archived",
                        SnapshotConditions.AttrEquals(
                            ResourceAttributeKeys.LaboratoryStatus,
                            ResourceAttributeKeys.LaboratoryStatuses.Draft))
                ]),

            // attempt.submit:
            // Vlasništvo proverava G7, status proverava G8.
            [AccessActions.AttemptSubmit.Id] = CreateSet(
                [
                    CreateRule(
                        "rule.attempt.submit.in-progress",
                        SnapshotConditions.StatusIn("InProgress"))
                ]),

            // attempt.read.course:
            // Uloga i delegacija proveravaju se kroz G6/G7.
            [AccessActions.AttemptReadCourse.Id] = CreateSet(
                [
                    CreateRule(
                        "rule.attempt.read-course.awaiting-manual-review",
                        SnapshotConditions.StatusIn("AwaitingManualReview"))
                ]),

            // attempt.review:
            // Uloga i delegacija proveravaju se kroz G6/G7.
            [AccessActions.AttemptReview.Id] = CreateSet(
                [
                    CreateRule(
                        "rule.attempt.review.awaiting-manual-review",
                        SnapshotConditions.StatusIn("AwaitingManualReview"))
                ])
        };

        var rules = new Dictionary<string, RuleSet<EvaluationSnapshot>>(StringComparer.Ordinal);
        foreach (var (action, definition) in definitions)
        {
            if (definition.Error is { } error)
            {
                return AccessResult<IReadOnlyDictionary<string, RuleSet<EvaluationSnapshot>>>.Failure(error);
            }

            rules.Add(action, definition.Value!);
        }

        return AccessResult<IReadOnlyDictionary<string, RuleSet<EvaluationSnapshot>>>.Success(
            rules.ToFrozenDictionary(StringComparer.Ordinal));
    }

    private static AccessResult<Rule<EvaluationSnapshot>> CreateRule(
        string id, AccessResult<ICondition<EvaluationSnapshot>> condition) =>
        condition.Error is { } error
            ? AccessResult<Rule<EvaluationSnapshot>>.Failure(error)
            : Rule<EvaluationSnapshot>.Create(id, condition.Value);

    private static AccessResult<RuleSet<EvaluationSnapshot>> CreateSet(
        IReadOnlyList<AccessResult<Rule<EvaluationSnapshot>>> requirements,
        IReadOnlyList<AccessResult<Rule<EvaluationSnapshot>>>? prohibitions = null)
    {
        var error = requirements.Concat(prohibitions ?? []).Select(rule => rule.Error).FirstOrDefault(error => error is not null);
        return error is not null
            ? AccessResult<RuleSet<EvaluationSnapshot>>.Failure(error)
            : RuleSet<EvaluationSnapshot>.Create(requirements.Select(rule => rule.Value!),
                prohibitions?.Select(rule => rule.Value!));
    }
}
