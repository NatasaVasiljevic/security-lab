# ACC-04 — Concrete-resource authorization (J)

Specification §4.2: a student must not read another student's attempt even via a direct URL. The selected resource is an attempt; its owner and course are resolved server-side.

| Use case derived from the requirement | Current flow | Evidence / prerequisite |
|---|---|---|
| Read own attempt | Cookie subject → current active account → attempt metadata → current course membership → shared decision → snapshot-bound answer read | `ConcreteReadChecksOwnershipMembershipAndTeachingRole`; trusted account/membership/ATT adapters |
| Reject direct URL/ID substitution | Foreign and missing attempt return the same public 404 JSON | `ForeignAndMissingAreIdenticalEvenWithMembershipOutage` |
| Review an attempt awaiting manual review as course teacher (KT2 / ACC-08) | Active same-course Teacher membership, `AwaitingManualReview`, and an exact match to the ACC-08-approved snapshot, including its version | `Acc04CourseTeacherCanReviewOnlyAnAttemptAwaitingManualReview`, `Acc04CourseReviewRejectsAnAnswerWhenAccessApprovedADifferentVersion`, `DelegatedAssistantCannotReviewAndTeacherLosesAccessOnNextRequest` |
| Update own unsubmitted draft | Student owner, active membership, InProgress, nonblank ≤4000 characters, expected version; one atomic write | `DraftUpdatePersistsAndStaleVersionFailsWithMetadataOnlyAudit`, CAS test |
| Preserve historical states | Submitted and Completed attempts cannot be overwritten | `SubmittedAndCompletedAttemptsAreImmutable` |
| Reject missing/blocked identity, missing membership, provider outage | Fail closed; denial has no answer or internal reason | `DependencyOutageDeniesOwnerReadAndWriteWithoutMutation` |

The update operation is an explicit starter use case for demonstrating a second primary operation. It is not an implementation of submissions, evaluation, grading, or all ATT features. Teacher membership is consumed from its provider; this code does not assign teaching roles. Assistants have no implicit review power. Administrative grants do not grant answer access.

Actions: `attempt.read`, `attempt.read.course` (review), `attempt.draft.update`; resource type `attempt`; policy `acc04.ownership`, version `v4`.

Architecture and DFD: `diagrams/acc04-architecture.svg` and `diagrams/acc04-dfd.svg`. See `BACKLOG.md` for order/prerequisites and `CONTRACTS.md` for provider ownership.


KT2 runtime progression is in `KT2.md`: real Identity sessions, the shared
membership contract, central read policies, an ATT transport adapter and snapshot/CAS
checks. Course review passes the ACC-08-approved snapshot to `authorized-read`.
If it differs from the service snapshot or cannot be established, the service returns
the same public 404 as other denied reads without requesting the answer from ATT.
`Acc04UsesPersistentMembershipAndRejectsSameSessionAfterLeavingCourse`
uses the real ACC-02 PostgreSQL membership provider and an ATT contract double.
The live demo uses doubles for ATT and course membership. Integration with a
real ATT provider remains unverified. Current diagrams are
`diagrams/acc04-kt2-architecture.svg` and `diagrams/acc04-kt2-dfd.svg`.
