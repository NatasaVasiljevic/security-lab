# Contract: `IAuditWriter` (Audit module)

| | |
|-|-|
| **Owner** | Team 12, Audit component (AUD-01, AUD-06) |
| **Version** | 0.1 (draft, not yet accepted by the consumers listed below) |
| **Spec reference** | Specification 3.1: structured security record, without personal secrets or sensitive solutions |
| **Requirements** | AUD-01, AUD-03, AUD-04, SEC-02, OPS-05 |

Until a consumer confirms it in a reviewed pull request, every name, field and limit below is a
proposal. Nothing here is claimed as an existing or accepted API.

## Purpose

Any module that performs a security-relevant action (login, change of rights, denied access)
reports it through one contract. The Audit module validates the report, adds the trusted
context (who, when, which request) and stores it as an append-only record. AUD-06 later reads
those records for teachers, filtered by course on the server.

## What this contract is not

- **Not a technical log.** `ILogger` output is for diagnostics. An audit record is a security
  record with an owner, a schema and access control.
- **Not the attempt action log.** `AttemptAction` (ATT-08) belongs to the Attempts module.
- **Not laboratory data.** Scenarios 5.2 and 5.7 use synthetic events, never the platform audit.

## Visibility and dependency direction

- Types in `Platform.Audit.Contracts`, the composition extensions and the PostgreSQL
  transactional writer are public integration entry points.
  Domain, application and infrastructure types of the module are `internal`.
- `Platform.Access` does **not** reference `Platform.Audit`. The host (`Platform.Api`) connects
  them with an adapter that implements `IAccessAuditWriter` and calls this contract (story S-13).
- Producers never read or write the audit table directly.

## Members

### `IAuditWriter`

```csharp
public interface IAuditWriter
{
    ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft,
        CancellationToken cancellationToken = default);
}
```

The usual entry point. The caller describes **what** happened. The writer takes the actor and
the correlation ID from the trusted server context of the current request, and the time from
`TimeProvider` (UTC). The caller cannot set the actor, the time or the correlation ID.

### `ITrustedAuditWriter`

```csharp
public interface ITrustedAuditWriter
{
    ValueTask<AuditWriteResult> WriteAsync(
        AuditEventDraft draft,
        AuditContext context,
        CancellationToken cancellationToken = default);
}
```

For server-side adapters only, when the actor is already confirmed but is not yet (or no longer)
in the request context:

- successful login: credentials were verified, the session is not issued yet;
- the Access adapter: it forwards the subject of an access decision that was already evaluated;
- the LabVisibility adapter (Team 6, AUT-04, AUT-07), also on ordinary HTTP paths: it forwards the subject
  that its own access decision already evaluated; the actor comes from the server session, never from the request;
- background jobs, such as expiry of a delegation: the actor is a service identity.

`AuditContext` must never be built from an HTTP body, query string or arbitrary header. The
compiler cannot enforce this; it is checked in code review (see residual risk below).

### `AuditEventDraft`

| Field | Type | Rule |
|-|-|-|
| `EventType` | `string` | Required. Must be a type from the catalog below. An unknown type is rejected. |
| `Outcome` | `AuditOutcome` | Required. Must be allowed for that event type. |
| `CourseId` | `Guid?` | Required, forbidden or optional depending on the event type. Comes from a trusted business context, never from client input. |
| `Resource` | `AuditResourceRef?` | The subject of the change (for example the account whose rights changed). It is not the actor. |
| `Details` | `IReadOnlyDictionary<string, string>?` | Only keys allowed for that event type, with string values. No nested objects. |
| `EventId` | `Guid?` | Optional idempotency key. Required for producers that retry or use an outbox. When `null`, the writer generates one. |

### `AuditOutcome`

| Value | Meaning |
|-|-|
| `Success` | The action was carried out and persisted. |
| `Denied` | The action was refused by an authorization or policy check. |
| `Failure` | The action was allowed but failed (invalid input, missing target, technical error). |

A technical failure is never recorded as `Success`.

### `AuditResourceRef`

`AuditResourceRef(string Type, string Id)`. `Type` is one of `Account`, `Course`, `Delegation`, `Revision`, `Group`, `Attempt`.
Only schemas that explicitly name `Group` or `Attempt` accept that resource type.
`Id` has at most 64 characters: ASCII letters, digits, `-` and `_`.

### `AuditContext` and `AuditActor`

```csharp
public sealed record AuditContext(AuditActor Actor, string CorrelationId);
public sealed record AuditActor(AuditActorKind Kind, Guid? Id);
public enum AuditActorKind { User, Service, Anonymous }
```

| Kind | `Id` | Used for |
|-|-|-|
| `User` | required | an authenticated person |
| `Service` | required | a registered service identity (background job) |
| `Anonymous` | must be `null` | a caller without a confirmed identity, for example a failed login |

The email address or user name typed into a login form is **not** an actor and is never stored.
Users sometimes type their password into that field.

`CorrelationId` has 1 to 64 characters: ASCII letters, digits, `-`, `_` and `.`. One request can
produce several events with the same correlation ID, so it is not a deduplication key.

### `AuditWriteResult`

```csharp
public sealed record AuditWriteResult(
    AuditWriteStatus Status,
    AuditRejectionCode RejectionCode,
    Guid? EventId);

public enum AuditWriteStatus { Recorded, Rejected, Unavailable }
```

| Status | Meaning | Producer must |
|-|-|-|
| `Recorded` | The event is stored. `EventId` identifies it. | continue |
| `Rejected` | The draft breaks the contract. Nothing is stored. `RejectionCode` says why. | treat it as a defect in its own code; do not confirm a privileged change |
| `Unavailable` | Storage failed. Nothing is guaranteed to be stored. | treat it as failure (see producer obligations) |

`AuditRejectionCode` values: `None`, `UnknownEventType`, `OutcomeNotAllowed`, `CourseRequired`,
`CourseNotAllowed`, `InvalidResource`, `InvalidContext`, `UnknownDetailKey`, `ForbiddenDetailKey`,
`InvalidDetailValue`, `DetailsTooLarge`, `EventIdConflict`.

The writer does not throw for expected failures. The only exception it lets through is
`OperationCanceledException` when the caller's token was cancelled before the event was stored.

**Repeated `EventId`:** the same `EventId` with the same content returns `Recorded` with that
`EventId` and stores nothing new. The same `EventId` with different content returns `Rejected`
with `EventIdConflict` and never replaces the stored record.

Schemas may require a caller-supplied event ID through `AuditEventSchema.RequiresEventId`
(default false). For `account.locked`, a missing or empty ID is rejected with
`EventIdConflict` before the clock or store is used. Existing event types retain
their optional-ID behavior. A retry must reuse the saved ID, not ask the writer to generate one.

For compatibility with the existing writer's empty-ID rejection, `EventIdConflict`
also covers a missing required ID here; it does not always mean that a stored row
with different content was found. Dispatchers must distinguish invalid saved input
(missing/empty ID) from a conflict returned for a valid ID during delivery. Both
remain unacknowledged and require a safe diagnostic; neither is a transient retry.

## Producer obligations

1. **Privileged change that was allowed** (status change, role change, delegation): the business
   change may be confirmed only when its audit record is guaranteed. Either both are committed in
   one transaction, or the change and an outbox entry are committed together. Which of the two is
   decided in D3 (stories S-12 and S-16). Returning an error after the change is already committed
   is not fail-closed.
2. **Denied action:** the denial stays a denial even if the audit write fails. The producer raises
   a technical alarm without secrets. An audit failure never grants access.
3. **Audit of an action that is already committed:** pass `CancellationToken.None` (or hand the
   event to the outbox), so that a cancelled HTTP request does not lose the record.
4. **Never put into a draft:** passwords (even wrong ones), tokens, cookies, session identifiers,
   `Authorization` headers, evaluation keys, student answers, request or response bodies, typed
   login names or any free text. For MFA, a TOTP code, Base32 secret, `otpauth://` URI, ciphertext
   or session value MUST NOT appear in a draft or an alarm.
5. **Successful MFA state changes:** `auth.mfa.enabled` and `auth.mfa.verified` with `Success`
   MUST be written through `ITransactionalAuditWriter` in the same transaction as the state
   change. Without `Recorded`, the transaction MUST NOT commit and the response MUST be `503`.
6. **Rejected MFA attempts:** a rejection MUST stay a rejection even when the audit write fails.
   An audit failure MUST NOT turn a denied attempt into a successful operation.
7. **Account creation (IDN-01, proposed agreement):** write `account.created` with `Success`
   through `ITransactionalAuditWriter` in the same database transaction as the new account.
   Without `Recorded`, do not commit. Confirm creation only after commit succeeds. If a database
   failure prevents confirmation of the commit, return `503`; the outcome may be unknown, so
   the client should verify whether the account exists before retrying. Invalid input and
   identifier conflicts produce a separate `Failure` audit attempt without a resource. If that
   audit attempt fails, retain the refusal and log a diagnostic without sensitive data.
   Team 12 confirmation of this integration remains pending.

## Identity producer methods (US-23)

| Method | Event type | Outcome | Allowed `reasonCode` |
|-|-|-|-|
| `MfaEnrollmentStartedAsync` | `auth.mfa.enrollment.started` | Success | none |
| `MfaEnrollmentRefusedAsync` | `auth.mfa.enrollment.started` | Failure | required: `invalid_password`, `account_locked` (IDN-06 step-up, #252) |
| `MfaEnabledAsync` | `auth.mfa.enabled` | Success | none |
| `MfaEnableFailedAsync` | `auth.mfa.enabled` | Failure | required: `invalid_code`, `no_valid_enrollment`, `already_enabled`, `invalid_enrollment`, `session_inactive`, `session_rotation_failed` |
| `MfaVerifiedAsync` | `auth.mfa.verified` | Success | none |
| `MfaVerifyFailedAsync` | `auth.mfa.verified` | Failure | required: `invalid_code`, `replayed_code`, `invalid_secret`, `session_inactive` |
| `MfaVerifyDeniedByAttemptLimitAsync` | `auth.mfa.verified` | Denied | required: `attempt_limit` |
| `SessionRevokedAsync` | `auth.session.revoked` | Success | none; uses `revocationCause=user_request` and `revokedHandle` |
| `SessionRevokedByMfaPolicyAsync` | `auth.session.revoked` | Success | `revocationCause=mfa_policy`; service actor; no session identifier |
| `SessionRevokeFailedAsync` | `auth.session.revoked` | Failure | `not_found` and other stable codes |

The Identity producer never accepts an MFA code, secret, TOTP secret, `otpauth://` URI, password,
cookie, token or other credential. `correlationId` comes from `ICorrelationContext` in HTTP flows,
as used by `SessionController` and `LogoutService`; it must not come from a caller-controlled header.
Each session revoked by the MFA policy produces its own event. Because the event intentionally omits
the session identifier, revocations for the same account can otherwise look identical; their request
correlation IDs distinguish them, so they are not duplicate events.

### MFA outcome semantics

A wrong or replayed TOTP code is a `Failure`, like a wrong password in `auth.login`. Hitting the
attempt limit is `Denied`, like `auth.login.throttled`. In contrast, `auth.mfa.backup_code.rejected`
is always `Denied`; AUD-06 filters by outcome therefore keep a rejected TOTP code distinct from a
rejected backup code or an attempt-limit denial.

## Event catalog (schema version 1)

| Event type | Producer (requirement) | Outcomes | Actor | Course | Resource | Allowed details |
|-|-|-|-|-|-|-|
| `auth.login` | Identity (IDN-02) | Success, Failure | Success: `User`. Failure: `Anonymous`, or `User` once the credentials are verified (inactive account, MFA state or session unavailable) | forbidden | optional `Account` (the account that logged in, or the locked or refused target) | `reasonCode`, `sourceAddress` |
| `auth.logout` | Identity (IDN-02) | Success | `User` | forbidden | none | none |
| `auth.login.throttled` | Identity (IDN-05) | Denied | `Anonymous` | forbidden | none | none |
| `auth.mfa.throttled` | Identity (IDN-05, SEC-04 HTTP limit) | Denied | `Anonymous` | forbidden | none | none |
| `auth.mfa.enrollment.started` | Identity (IDN-06) | Success, Failure | `User` | forbidden | `Account` (required) | `reasonCode` required on Failure: `invalid_password`, `account_locked` |
| `auth.mfa.enabled` | Identity (IDN-06) | Success, Failure | `User` | forbidden | `Account` (required) | `reasonCode` required on Failure: `invalid_code`, `no_valid_enrollment`, `already_enabled`, `invalid_enrollment`, `session_inactive`, `session_rotation_failed` |
| `auth.mfa.verified` | Identity (IDN-06) | Success, Failure, Denied | `User` (recognized after password verification, MFA-pending session) | forbidden | `Account` (required) | `reasonCode` required on Failure: `invalid_code`, `replayed_code`, `invalid_secret`, `session_inactive`; on Denied: `attempt_limit` |
| `auth.session.revoked` | Identity (IDN-07, US-32) | Success, Failure | Success: `User` or `Service`; Failure: `User` | forbidden | `Account` (required) | `revocationCause` (`user_request`, `mfa_attempts_exceeded`, `mfa_policy`), optional `revokedHandle` (omitted for `mfa_policy`), `reasonCode` (Failure only, free Code) |
| `account.status.changed` | Identity (IDN-03), Admin (ADM-01) | Success, Denied, Failure | `User` or `Anonymous` (Denied, not logged in) | forbidden | `Account` (required) | `oldStatus`, `newStatus`, `reasonCode` |
| `account.unlocked` | Identity (IDN-05, administrator unlock) | Success, Denied, Failure | `User` or `Anonymous` (Denied, not logged in) | forbidden | `Account` (required) | `lockoutEnd`, optional `lockoutKind` = `password`, `mfa`, `both` (both fields Success only), `reasonCode` |
| `account.locked` | Identity (IDN-05, committed password-lockout transition; delivery not wired yet) | Success only | `Service`, producer uses `IdentityAuditPrincipal.ServiceActorId` | forbidden | `Account` (required, non-empty UUID) | Exactly three required details: `lockoutKind=password`, `lockoutStartedAt`, `lockoutEnd`; no `reasonCode`. Persisted non-empty `EventId` required. |
| `account.created` | Identity (IDN-01, administrator creates an account), Admin (ADM-01) | Success, Denied, Failure | `User` or `Anonymous` (Denied, not logged in) | forbidden | `Account` (optional: Success names the new account, a refusal has none) | `reasonCode` required on Failure: `invalid_email`, `weak_password`, `identifier_taken`. The e-mail is never recorded |
| `session.rotated` | Session security, Team 09 (IDN-11) | Success, Denied, Failure | `User` | forbidden | `Account` (required) | `trigger`, `reasonCode` |
| `course.created` | Team 21 (ACC-01) | Success, Denied, Failure | `User`, also `Anonymous` on Denied | required | `Course`, required on Success | `reasonCode` |
| `course.archived` | Team 21 (ACC-01) | Success, Denied, Failure | `User`, also `Anonymous` on Denied | required | `Course` (required) | `reasonCode` |
| `course.group.created` | Team 21 (ACC-06) | Success, Denied, Failure | `User`, also `Anonymous` on Denied | required | `Group`, required on Success | `reasonCode` |
| `course.group.member.added` | Team 21 (ACC-06) | Success, Denied, Failure | `User`, also `Anonymous` on Denied | required | `Account` of the member (required) | `groupId` (required), `reasonCode` |
| `course.group.member.removed` | Team 21 (ACC-06) | Success, Denied, Failure | `User`, also `Anonymous` on Denied | required | `Account` of the member (required) | `groupId` (required), `reasonCode` |
| `course.member.role.changed` | Memberships, Team 10 (ACC-02 enrollment), Memberships (ACC-03) | Success, Denied, Failure | `User` or `Anonymous` (Denied) | required | `Account` (required) | `oldRole`, `newRole`, `reasonCode` |
| `course.delegation.granted` | Memberships (ACC-07) | Success, Denied, Failure | `User` or `Anonymous` (Denied) | required | `Account` (required) | `action`, `delegationId`, `reasonCode` |
| `course.delegation.revoked` | Memberships (ACC-07) | Success, Denied, Failure | `User` or `Anonymous` (Denied) | required | `Account` (required) | `action`, `delegationId`, `reasonCode` |
| `course.delegation.expired` | Memberships (ACC-07), background job | Success | `Service` | required | `Account` (required) | `action`, `delegationId` |
| `access.denied` | Access, Team 3 (ACC-05), through the host adapter | Denied | `User` or `Anonymous` | optional, only from a trusted resource resolver | optional | `action`, `denialReason`, `policyId`, `policyVersion` |
| `lab.visibility.accessed` | Lab visibility, Team 6 (AUT-04, AUT-07) | Success, Denied, Failure | Success, Failure: `User` or `Service` (evaluator, publication sync). Denied: `User`, `Service` or `Anonymous` | optional, only from a trusted resource resolver (`LabPublicContent.CourseId`) | none | `action` and `laboratoryId` (both required), `reasonCode`. A successful `lab.student.view` is not a mandatory audit record (application log only). `action` is one of `LabVisibilityActions.Audited`: the four access actions plus `lab.publication.publish` and `lab.publication.archive` (AUT-07-2). A rejected publication is `Denied` with `reasonCode` `key_incomplete`, `invalid_transition` or `state_changed`, because a rule refused the attempt. A state change without a user is recorded as the `Service` actor `PublicationSyncPrincipal`. |
| `results.sensitive.accessed` | Results service (ACC-08) | Success | `User` (confirmed from the server session) | required | `Attempt` (required, non-empty UUID) | `grantId` (UUID), `policyId`, `policyVersion` (all required) |
| `laboratory.created` | Laboratories, Team 14 (LAB-01), `AuditLaboratoryMutationAudit` | Success, Denied, Failure | Success and Failure: `User`; Denied: `User` or `Anonymous` | optional `CourseId` | forbidden | `laboratoryId` required on Success, optional otherwise; `reasonCode` required on Denied or Failure and forbidden on Success; closed lists below |
| `laboratory.renamed` | Laboratories, Team 14 (LAB-01), `AuditLaboratoryMutationAudit` | Success, Denied, Failure | Success and Failure: `User`; Denied: `User` or `Anonymous` | optional `CourseId` | forbidden | `laboratoryId` required on Success, optional otherwise; `reasonCode` required on Denied or Failure and forbidden on Success; closed lists below |
| `laboratory.translation.added` | Laboratory localization, Team 14 (LAB-07), `AuditLocalizationAudit` | Success | `User` | required (course of the revision, read on the server) | `Revision` (required, UUID) | `laboratoryId` (UUID) and `language` (closed list: `en`), both required. Written only after the translation is stored. A refusal is `access.denied` (`lab.localization.translate`), so there is no Denied outcome; validation errors and conflicts change nothing and are not recorded. Never the translated text. Best effort, not in the transaction of the translation. |
| `audit.events.viewed` | Audit (AUD-06) | Success | `User` | required | `Course` (required) | `filterType`, `filterOutcome`, `filterFrom`, `filterTo`, `resultCount` |
| `assignment.deadline.extended` | Assignments, Team 15 (ASN-06) | Success, Failure | `User` | required (platform course GUID from the stored assignment) | `Account` of the student (UUID), required on Success | `assignmentId` (UUID, required), `previousDueAt` and `newDueAt` (UTC timestamps, required on Success, optional on Failure), `reasonCode` (Failure only, required): `invalid_student`, `archived`, `not_enrolled`, `invalid_deadline`, `save_failed`, `storage_unavailable`. Success is written by `IDeadlineExtensionStore.SaveAsync` through `ITransactionalAuditWriter` in the transaction of the new deadline (D3). A refusal is `access.denied` with `policyId` `asn06.forbidden`, so this type has no Denied outcome |
| `assignment.attempt.started` | Assignments, Team 15 (ASN-04) | Success, Failure | `User` | required (platform course GUID from the stored assignment) | `Attempt` (UUID of the new attempt), required on Success | `assignmentId` (UUID, required), `reasonCode` (Failure only, required): `not_available`, `storage_unavailable`. A refusal, including the attempt limit, is `access.denied` with `policyId` `asn04.forbidden` or `asn04.attempt_limit`, so this type has no Denied outcome |

`results.sensitive.accessed` records an authorization that allowed access; it does not assert that
the caller received or read the result. The producer takes the grant and policy metadata from its
own `IAccessDecision` result. Audit adds the trusted actor, time and correlation. Result content,
answers and free-text grant reasons are not recorded.

`reasonCode` is allowed for `Denied` or `Failure` in schemas that define it. It is required for
`auth.mfa.enrollment.started` and `auth.mfa.enabled` on `Failure`, and for `auth.mfa.verified` on
`Failure` or `Denied`; none of them requires it on `Success`, and the closed values for each outcome
are shown below. For `account.created`, the proposed IDN-01 producer contract requires one of
`invalid_email`, `weak_password`, or `identifier_taken` on `Failure`; the producer omits it on
`Success`. This account creation agreement still needs Team 12 confirmation. For
`laboratory.created` and `laboratory.renamed`, `reasonCode` is required on Denied or Failure,
forbidden on Success, and restricted to the outcome-specific lists below. In other schemas,
`reasonCode` remains optional and uses the free Code format. For
`auth.session.revoked`, it remains Failure-only and free Code. A refused `auth.mfa.enrollment.started`
(wrong password or locked account at the step-up check) never carries the password. An empty GUID is
never a valid `CourseId`.

The catalog is `AuditEventCatalog` in `Platform.Audit.Contracts`, so producers can see what each
type allows. The checks are done by the internal `AuditDraftValidator` in
`Platform.Audit.Application`, which the writer (story S-06) calls before storing an event.

### Detail value formats

| Key | Format |
|-|-|
| `reasonCode` | Code: `^[a-z][a-z0-9_]{0,31}$`. Closed lists: `auth.mfa.enrollment.started` Failure: `invalid_password`, `account_locked`; `auth.mfa.enabled` Failure: `invalid_code`, `no_valid_enrollment`, `already_enabled`, `invalid_enrollment`, `session_inactive`, `session_rotation_failed`; `auth.mfa.verified` Failure: `invalid_code`, `replayed_code`, `invalid_secret`, `session_inactive`; Denied: `attempt_limit`. For the proposed `account.created` Failure contract: `invalid_email`, `weak_password`, `identifier_taken`. For `laboratory.created` and `laboratory.renamed`: Denied requires `unauthenticated` or `access_denied`; Failure requires `invalid_title`, `invalid_course`, `not_found` or `storage_failed`; forbidden on Success. `assignment.deadline.extended` Failure: `invalid_student`, `archived`, `not_enrolled`, `invalid_deadline`, `save_failed`, `storage_unavailable`; `assignment.attempt.started` Failure: `not_available`, `storage_unavailable`. Other events (including `auth.session.revoked`) retain free Code values. |
| `revocationCause` | Closed list: `user_request`, `mfa_attempts_exceeded`, `mfa_policy` (Code format; `mfa_policy` is a successful service-actor event and must omit `revokedHandle`). |
| `revokedHandle` | UUID |
| `oldStatus`, `newStatus` | one of `active`, `blocked`, `archived` |
| `oldRole`, `newRole` | one of `none`, `student`, `teacher`, `assistant` |
| `action`, `filterType` | action or event type: `^[a-z][a-z0-9]*(\.[a-z][a-z0-9]*)+$`, at most 64 characters (same rule as `ActionId` in `Platform.Access`) |
| `denialReason` | one of `unauthenticated`, `account_not_active`, `unknown_action`, `no_policy`, `policy_denied`, `policy_error` |
| `policyId` | `^[a-z][a-z0-9_.-]{0,63}$` |
| `policyVersion` | `^v[0-9]{1,4}(\.[0-9]{1,4}){0,2}$` |
| `delegationId` | UUID |
| `groupId` | Non-empty UUID in hyphenated form |
| `laboratoryId` | UUID |
| `language` | Code; for `laboratory.translation.added` only `en` (LAB-07: Serbian is the revision text and is never stored as a translation) |
| `grantId` | UUID |
| `assignmentId` | UUID (ASN-04, ASN-06) |
| `previousDueAt`, `newDueAt` | UTC timestamp, ISO 8601, ending with `Z` (ASN-06) |
| `filterOutcome` | one of `success`, `denied`, `failure` |
| `filterFrom`, `filterTo`, `lockoutStartedAt`, `lockoutEnd` | UTC timestamp, ISO 8601, ending with `Z`, with at most seven fractional digits |
| `lockoutKind` | For `account.locked`: required, only `password`. For successful `account.unlocked`: optional, one of `password`, `mfa`, `both`. |
| `resultCount` | integer from 0 to 100000 |
| `trigger` | code: `^[a-z][a-z0-9_]{0,31}$`, for example `login`, `mfa_completed`, `reauth_for_sensitive_change`, `role_changed` |
| `sourceAddress` | plain IPv4 (dotted decimal) or IPv6 address, at most 45 characters, only `[0-9a-fA-F.:]` (no zone id, brackets or port); the producer normalizes the address and omits the detail when it is not valid (IDN-22) |

## Limits

| Item | Limit |
|-|-|
| `EventType` | at most 64 characters, same pattern as `action` |
| Detail keys per event | at most 20 |
| Detail key | `^[a-z][a-zA-Z0-9]{0,31}$`, and it must be allowed for the event type |
| Detail value | its format above; at most 64 characters; no control characters |
| All details together | at most 2048 bytes after serialization to UTF-8 JSON |

Details are checked in this order: number of keys and total size first, so an oversized input is
refused before any per-key work; then, for each key, the forbidden-name check, the allowlist and
the value format.

The allowlist is the primary control. As an additional check, a key whose name contains
`password`, `passwd`, `secret`, `token`, `authorization`, `apikey`, `cookie` or `session`
(ignoring case) is rejected with `ForbiddenDetailKey` even if someone adds it to the catalog by
mistake. A rejected value is never copied into a log, exception message or HTTP response.

## Versioning

- The contract has a version (now `0.1`). Every stored event records the schema version of its
  type (now `1`).
- Adding a new event type needs a catalog entry, its detail schema and a test. It does not break
  existing producers.
- Removing or renaming a field, an enum value or an event type, or changing what an outcome
  means, is a breaking change even if no method signature changes. It needs a migration plan
  (OPS-05).

## Consumers

| Team / module | Events | Current state |
|-|-|-|
| Identity, Teams 1 and 2 (IDN-01, IDN-02, IDN-03, IDN-05, IDN-06) | `auth.*`, `account.created`, `account.status.changed`, `account.unlocked` | Uses this contract. `IdentityAuditProducer` maps login, logout and MFA outcomes (`ITrustedAuditWriter`; MFA enabled and MFA verified through `ITransactionalAuditWriter` in the identity transaction). Account creation, status change and unlock write through `ITransactionalAuditWriter`. The old `LoggerAuditWriter` is removed. |
| Identity (IDN-05, lockout transition) | `account.locked` | Catalog and pure `AccountLockoutAuditMapper` are prepared for review. PostgreSQL tests prove trusted delivery and deduplication of prepared messages. Automatic transition capture, Identity outbox/migration and dispatcher are not implemented by this change. |
| Access, Team 3 (ACC-05, ACC-08) | `access.denied` | Calls `IAccessAuditWriter`; today `NullAccessAuditWriter`. Connected by the host adapter (S-13). |
| Courses and groups, Team 21 (ACC-01, ACC-06) | `course.created`, `course.archived`, `course.group.created`, `course.group.member.added`, `course.group.member.removed`, service-level `access.denied` for ACC-01 | Team 12 approved all five event schemas. ACC-01 course mutations are wired in M1-09. ACC-06 producers are not wired to transactional Audit. Production database configuration is unverified. |
| Memberships and delegation (ACC-03, ACC-07) | `course.*` | Not on `main` yet. |
| Revision publishing (AUD-02) | not in this version | Can add its event type through a catalog change. |
| Audit query (AUD-06) | `audit.events.viewed` | Our own story S-14/S-15. |
| Lab visibility, Team 6 (AUT-04, AUT-07) | `lab.visibility.accessed` | `AuditWriterLabVisibilityAudit` calls `ITrustedAuditWriter` with its own 1 s timeout (PR #226). |
| Laboratories, Team 14 (LAB-01 and LAB-03) | `laboratory.created`, `laboratory.renamed`; service-level `access.denied` | Uses `IAuditWriter` through `AuditLaboratoryMutationAudit` and `AuditLabAccessAudit`. Mutation writes are best effort and not transactional with the laboratory. LAB identity and Audit identity are not yet integrated; attribution and duplicate-denial limitations are described below. Follow-up to PR #440; Team 12 confirmed the mutation contract in [the PR #467 review](https://github.com/owlCoder/security-lab/pull/467#pullrequestreview-6185562878). |
| Laboratory localization, Team 14 (LAB-07) | `laboratory.translation.added`; refusals through Access (`access.denied`) | Uses `IAuditWriter` through `AuditLocalizationAudit` after the translation is stored in PostgreSQL. The course comes from the REV revision, the actor from the IDN session. Best effort: a writer failure is logged as a warning and does not undo the stored translation. |
| Assignments, Team 15 (ASN-04, ASN-06) | `assignment.deadline.extended`, `assignment.attempt.started`, `access.denied` | Proposed by Team 15 (member 5) for Team 12 review. `AssignmentAuditWriter` writes refusals as `access.denied`, failures and started attempts through `IAuditWriter`. The successful extension is written by `IDeadlineExtensionStore.SaveAsync` (member 1) through `ITransactionalAuditWriter`, with the draft from `AssignmentAuditDrafts`; that store is not on `main` yet. Without a platform course GUID nothing is sent and an alarm is logged. |

### Password-lockout transition (IDN-05, `account.locked`)

This is an additive schema-version-1 contract implementation for review, based on
[the Team 12 answer](https://github.com/owlCoder/security-lab/pull/431#issuecomment-7415450003)
and [the catalog owner's proposal approval](https://github.com/owlCoder/security-lab/pull/431#pullrequestreview-6197374585).
Approval of the proposal is not presented as final approval of this implementation.

`account.locked/Success` means the password-lockout state actually transitioned.
It is distinct from `auth.login/Failure` with `reasonCode=account_locked`, which
also describes later refused attempts against an already locked account. Those
login and HTTP throttling events keep their existing semantics and actors.

The Identity policy is the actor: `Service` with `IdentityAuditPrincipal.ServiceActorId`.
The confirmed account is the required target, not the actor; `CourseId` is forbidden.
All three details are required: `lockoutKind=password`, `lockoutStartedAt` and
`lockoutEnd`. No other detail is allowed, including `reasonCode`, source address,
email, credential, token or request body. MFA transitions need a separate agreement.

`OccurredAt` remains the Audit server's insertion time. The producer cannot set it.
The actual state-transition time is the saved UTC `lockoutStartedAt`; delivery can
occur after `lockoutEnd`. A retry of an already recorded event does not change its
original `OccurredAt`. Both detail timestamps preserve up to seven fractional digits.

The planned Identity transaction must persist the transition and its immutable
delivery facts together, at both `ReserveAttemptAsync` and `LockIfLimitReachedAsync`.
It must assign the event ID and save the account, server correlation and times once.
An already locked account must not create another transition message. The pure
`AccountLockoutAuditMapper` prepares a draft/context pair from these facts, normalizes
UTC without changing the instant, fixes the service actor, and rejects missing IDs,
invalid saved correlation or a non-positive interval. It does not access storage,
generate replacement values or prove that the supplied facts were committed.

The catalog validator checks the format of both UTC timestamps, not their ordering.
`lockoutEnd > lockoutStartedAt` is deliberately an Identity producer invariant enforced
by the mapper; syntactically valid reversed/equal times can pass the shared validator
if a trusted producer bypasses that mapper. A future dispatcher must retain this
producer validation rather than treating catalog acceptance as proof of a real transition.

The eventual outbox must retain the prepared actor as well as the correlation and
payload. First delivery and retries must use the same persisted representation,
including timestamp precision; they must not rebuild times from the current clock
or replace the stored context with a current HTTP/session actor.

A future dispatcher must use `ITrustedAuditWriter.WriteAsync(draft, context)` without
an ambient HTTP request, and replay the exact saved event ID, actor, correlation,
account and details. Same-ID/same-content delivery returns `Recorded`; changed content
returns `Rejected(EventIdConflict)` without overwriting history. Only `Recorded`
permits acknowledgement. `Unavailable` requires retaining the message for retry;
`Rejected` requires retaining the problem and a safe operational alarm, not a false
acknowledgement or an unbounded silent loop. Existing deduplication is unchanged.

**Implementation boundary:** this change supplies the catalog, mapper and contract/
PostgreSQL delivery tests. It does not add the Identity outbox, migration, atomic
transition capture, dispatcher, leases, restart recovery or automatic retry scheduling.
Those still need the Identity owner's storage agreement and integration work.
No login path calls the mapper yet, so guaranteed recording of every lockout is
not claimed. No Audit database migration is required for the additive event type.
The Identity outbox will require its own migration. This work does not close #270.

### Team 21 event schemas and integration status

Team 12 approved all five mutation event schemas and kept schema version 1.
All five require a non-empty `CourseId` from trusted business data, and a successful
mutation requires the corresponding resource. Only schemas that explicitly list
`Group` accept that resource type.
Supplied resource IDs and the required `groupId` detail are non-empty UUIDs in
hyphenated form. A denied or failed creation with a known course can omit
its resource when the target does not exist. `reasonCode` is optional and allowed
only on Denied or Failure. Names, material content and free text are excluded.
Use the validated server session for the actor and platform `ICorrelationContext`
for the correlation ID. Audit supplies the timestamp.

For service-level ACC-01 denials after central Access allows the request, M1-09
uses `access.denied`. For `course.archive`, record one event with outcome
`Denied` and `action=course.archive`, and preserve HTTP 404 even if the Audit
write fails. Omit `CourseId` and `Resource` when the route is their only
source. Omit `policyId` and `denialReason` when the service cannot establish
them. The `access.denied` schema is unchanged. Reuse for `material.read` still
needs confirmation of the policy ID, reason mapping and trusted course
resolution.

For ACC-01 success events, the business transaction must use the database
with the Audit migration applied. Commit follows `IsRecorded`. The business
runtime role needs `CONNECT` on that database, `USAGE` on the `audit` schema
and `SELECT`, `INSERT` on `audit.audit_events`. Audit readers must target the
same physical database. Local restricted-role verification covers the test
configuration. The production database used by Team 21, Membership and Audit
and the actual runtime role names still need confirmation from the environment
owners. ACC-06 transactional producer integration is incomplete.
[Team 12 confirmation in #321](https://github.com/owlCoder/security-lab/issues/321#issuecomment-7322110899)


### Laboratory mutation producer (LAB-01, Team 14)

Both `laboratory.created` and `laboratory.renamed` use the schema-version-1 rules
in `AuditEventCatalog.LaboratoryMutation`. `CourseId` is optional (an empty UUID is
invalid), and `Resource` is forbidden. `laboratoryId` is a non-empty UUID detail:
it is required for Success and optional for other outcomes. The only other allowed
detail is `reasonCode`; titles, descriptions, old/new text, and caller-supplied
identity data are excluded.

| Outcome | Allowed actor | `reasonCode` |
|-|-|-|
| Success | `User` | forbidden |
| Denied | `User` or `Anonymous` | required: `unauthenticated`, `access_denied` |
| Failure | `User` | required: `invalid_title`, `invalid_course`, `not_found`, `storage_failed` |

A successful event describes a completed repository write. These producers use
ordinary `IAuditWriter`, not a shared transaction or outbox: the business change
remains when the Audit result is Rejected or Unavailable. The adapter reports
that result to the technical log without request content; this is not proof that
the audit record was stored. There is also a process-failure gap between the
business write and the audit write. Do not retry the business mutation just to
retry an audit record.

For a failed creation (`Failure` / `storage_failed`), omit `laboratoryId`: the
server-generated candidate ID does not identify a laboratory saved by this
attempt. For a rename rejected as `unauthenticated`, or when the initial lookup
finds no laboratory (`Failure` / `not_found`), also omit `laboratoryId`: the route
ID is supplied by the client and has not been verified as an existing target.
Once the target has been loaded, its known laboratory ID can remain in the
details when access is denied or the update fails, even if the HTTP result is
`404`. An ID in a Denied or Failure event is not by itself evidence that a
resource was created or changed.

**Identity integration limitation (also applies to LAB-03, D10):** LAB-01 decides
its caller through its local `IIdentityContext`: `FakeIdentityContext` reads
`X-Test-User` in Development, while other environments currently register
`AnonymousIdentityContext`. The ordinary Audit writer independently obtains its
actor from the validated IDN session through `ServerAuditContextProvider`, plus
server UTC time and correlation. It does not take its actor from `X-Test-User`.
Thus a teacher with a valid IDN session outside Development can produce a
Denied event with `reasonCode=unauthenticated` and a User actor: that reason
means the LAB-local identity was unauthenticated, not that no IDN session existed.
In Development, a fake LAB caller and the session actor can also differ. A fake
success without a real User session is rejected by the success actor rule.
Until LAB and IDN use the same validated caller, these records are **not reliable
proof of who attempted the LAB change**. Do not infer the fake caller from the
Audit actor or treat a LAB-local denial as evidence that the session was absent.
This limitation is documented here rather than bypassing the trusted context
with a header or caller-supplied actor.

**Two events for one service-level denial are intentional.** When a create or
rename is refused after the request reaches `LaboratoryService`, the existing
`AuditLabAccessAudit` produces `access.denied`, and the mutation adapter also
produces `laboratory.created` or `laboratory.renamed` with Denied and
`reasonCode=access_denied`. The first records the authorization decision; the
second records the mutation outcome. AUD-06 can display both when they belong
to the viewed course. They describe the same attempt, not two independent
attempts or two changes. A request rejected before the service need not have a
mutation event. Events can share a correlation ID, but correlation is not a
deduplication key and must not be used to discard one of the distinct event types.

This follow-up documents the types introduced by PR #440 and their current
producer behavior. It does not claim completed Identity integration or transactional
Audit guarantees. Team 12 confirmed the
`laboratory.created` and `laboratory.renamed` contract in
[the PR #467 review](https://github.com/owlCoder/security-lab/pull/467#pullrequestreview-6185562878).


## Test double

Planned, not in this version: `FakeAuditWriter` will implement both writer interfaces, record
every draft and return a result that the test sets (`Recorded`, `Rejected` with a code, or
`Unavailable`). It will not validate like the real writer, so a test that passes with the fake
does not prove the contract rules.
Those are proven by the Audit module's own tests.

## How the contract is verified (test group T03)

Planned tests in `backend/Platform.Audit.Tests`, each with its negative case:

- null draft or context: `Rejected`, `InvalidContext`, no clock or storage calls;
- unknown event type: `Rejected`, `UnknownEventType`, nothing stored;
- outcome not allowed for the type: `OutcomeNotAllowed`;
- missing or forbidden `CourseId`: `CourseRequired` / `CourseNotAllowed`;
- unknown detail key, forbidden key name, invalid value, too many keys, more than 2048 bytes;
- actor rules: `User` or `Service` without `Id`, `Anonymous` with `Id`: `InvalidContext`;
- every catalog entry accepts a valid example, so the catalog and its tests stay in sync.

## Residual risk

- `ITrustedAuditWriter` is a public interface, so the compiler cannot stop a module from
  passing a forged `AuditContext`. Mitigation: code review of every use, and only server
  adapters registered in composition.
- Append-only rules in the application do not protect against a database administrator or a
  fully compromised server process. Storage rights are handled in S-05/S-16.

## Open questions

| # | Question | Owner |
|-|-|-|
| 1 | ~~Does Identity switch to this contract or keep its own interface behind an adapter?~~ Settled: Identity uses this contract (login, logout, MFA through `IdentityAuditProducer`; status change and unlock with `reasonCode` through `ITransactionalAuditWriter`), and its own interface is removed (PR #196). | Member 9 with Teams 1 and 2 (D1) |
| 2 | Shared transaction or transactional outbox for privileged changes. | Members 2, 3 and 9 with producers (D3) |
| 3 | Is `auth.login` with valid credentials on a blocked account recorded with a `User` actor? (Proposed: yes; the identity is confirmed, the login is refused.) | Members 3, 8 and 9 with Team 1 |
| 4 | Who sees events without a course (global or administrator view)? Proposed: nobody through the teacher API. | Members 5, 7 and 9 with the assistant (D4) |
| 5 | Is an incoming `X-Correlation-Id` header accepted, and in which format? | Member 10 with the AUD-04 owner |
| 6 | Retention, archive and anonymization rules. | Members 2, 7 and 9 with the ADM owners (D8) |

Agreements with the consumers and producers listed above are tracked in
[INTEGRATION.md](INTEGRATION.md) (story S-11).

## Change history

| Version | Date | Change |
|-|-|-|
| 0.1 | 2026-11-03 | Initial draft for review (S-02) |
| 0.1 | 2026-11-23 | `account.unlocked` event type added (IDN-05, administrator unlock), with the new detail key `lockoutEnd`. Additive change: existing event types and producers are not affected, the schema version stays 1 |
| 0.1 | 2026-11-26 | US-23: required outcome-specific MFA `reasonCode` values and closed MFA/revocation cause lists. Additive change; schema version stays 1 |
| 0.1 | 2026-11-28 | #270 proposal for Team 12 review: `auth.mfa.throttled` and optional Success-only `account.unlocked.lockoutKind` (`password`, `mfa`, `both`). Existing producers remain valid; schema version stays 1. HTTP limiter and MFA unlock integration are separate follow-ups |
| 0.1 | 2026-11-28 | `course.member.role.changed`: Memberships, Team 10 (ACC-02 enrollment) added as a producer (`oldRole=none`, `newRole=student`), in the same PostgreSQL transaction as the membership (S11-06). Confirmed by Team 12 on PR #172. Additive change: existing event types and producers are not affected, the schema version stays 1 |
| 0.1 | 2026-11-29 | `auth.mfa.enrollment.started`: `Failure` with a required `reasonCode` (`invalid_password`, `account_locked`) for the IDN-06 step-up (#252). Additive change; schema version stays 1. Confirmed by Team 12 on PR #276 |
| 0.1 | 2026-11-29 | Team 12 accepts the #278 contract (PR #301): `auth.mfa.throttled` and `account.unlocked.lockoutKind`. For `both`, `lockoutEnd` is the latest cleared end; no separate MFA expiry field. No schema change; agreement in [INTEGRATION.md](INTEGRATION.md) S11-07 and status row S11-12. `auth.login` actor wording aligned with `LoginService` |
| 0.1 | 2026-12-01 | `account.created` event type added (IDN-01, administrator creates an account, ADM-01/AUD-01). The account and its record are one transaction; a refusal is a Failure with a closed `reasonCode` list and no resource. Additive change: existing event types and producers are not affected, the schema version stays 1. Needs Team 12 confirmation on the PR |
| 0.1 | 2026-12-01 | Team 12 approved the five ACC-01/ACC-06 mutation event schemas and the schema-specific `Group` resource type in #321. Schema version stays 1. Production database configuration remains unverified, and ACC-06 producer integration is incomplete. |
| 0.1 | 2026-12-04 | Follow-up to PR #440: document `laboratory.created` and `laboratory.renamed`, their outcome/actor rules, optional course, detail allowlist and closed reason lists; best-effort mutation writes, unpersisted creation ID omission, LAB/IDN attribution limitation (LAB-03 D10), and the intentional pair of denial events. Existing schemas and schema version 1 are unchanged. Team 12 confirmed the mutation contract in [the PR #467 review](https://github.com/owlCoder/security-lab/pull/467#pullrequestreview-6185562878). |
| 0.1 | 2026-12-04 | Implement the #431 `account.locked` proposal for catalog-owner review: Success/Service, required Account UUID without course, exactly three required details, required stable EventId, a pure Identity mapper and PostgreSQL delivery/deduplication tests. Existing schemas and schema version 1 are unchanged; Identity transition capture/outbox/dispatcher remain pending. |
| 0.1 | 2026-12-04 | Team 15 (ASN-04, ASN-06): `assignment.deadline.extended` and `assignment.attempt.started` added, Success and Failure only (a refusal stays one `access.denied` record), with the schema-specific `Attempt` resource type and the detail keys `assignmentId`, `previousDueAt`, `newDueAt`. Course required (platform course GUID). Additive change: existing event types and producers are not affected, the schema version stays 1. Needs Team 12 review on the PR |
| 0.1 | 2026-12-05 | Team 14 (LAB-07): `laboratory.translation.added` added, Success/User only, with required course, `Revision` UUID resource and the required details `laboratoryId` and `language` (`en`). Refusals stay one `access.denied` record. Additive change; schema version stays 1. Needs Team 12 review. |

## REV-05 integration (2026-11-06)

`AddAuditPersistence(connectionString)` registers the actual PostgreSQL store,
scoped `ITrustedAuditWriter` and `IAuditWriter`, and the singleton
`ITransactionalAuditWriter`. The ordinary writer has no invented ambient actor:
without a host-provided context it rejects that call. Trusted host producers use
an explicitly confirmed AuditContext. AddAudit() continues to provide correlation.

`ITransactionalAuditWriter.WriteAsync(draft, context, DbTransaction, ct)` validates
and appends using the supplied PostgreSQL transaction. The caller must commit
before reporting success. Audit schema and business mutation must share a database.
No internal Audit domain/store type is exposed to the producer. Failure is returned
as Rejected or Unavailable; RevisionReviews rolls its transaction back and returns 503.

The new successful event types are `revision.submitted`, `revision.returned` and
`revision.approved`. All require a User actor, a course, a Revision resource, and
`authorId` (UUID), `operationId` (UUID), `contentHash` (64 lowercase hex characters).
An approval/publication also requires `laboratoryId` (UUID) and `revisionNumber`
(integer 1..2147483647). Required fields are declared in AuditEventSchema.RequiredDetails
and enforced before insertion. EventId equals the committed review operation ID.
Retries are idempotent. Comments, snapshots, expected answers and secrets are not
accepted detail keys. Existing event schemas and historical schema-version-1 records
remain valid. This is a concrete local integration change for review, not a claim of
prior acceptance of the other proposals in this document.

## Account login history reader (IDN-22, #326)

`IAccountLoginEventReader` is the public read-only port introduced by Team 09 in #317.
It reads `auth.login` events for one account, filtering by account, Account resource,
inclusive time bounds and optional outcome in SQL before descending time/ID paging.
`AccountLoginEvent` exposes only time, outcome and source address; its `ToString()`
omits the address. It is not the course-bound AUD-06 reader.

The caller must derive account ID from a validated server session and mask the address
before returning an HTTP response. A request account ID or client identity header is
not authority. The reader itself is not an authorization boundary. The new partial
index changes neither these filters nor the returned fields.

Team 12 accepted this placement and owns the index and required PostgreSQL fixtures:
[agreement #326](https://github.com/owlCoder/security-lab/issues/326#issuecomment-7288564066).
At the inspected main `d4ce18cb`, the reader has no upper `take` bound and database errors
propagate. The requested bounded page size and explicit Unavailable result belong to
Team 09's follow-up; this index change does not claim they are implemented.
