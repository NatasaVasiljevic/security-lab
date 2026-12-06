# Project component: AUT — Authoring tool (drafts and templates)

**Team:** 11

**Student:** SopalovicDjordje (student ID: PR 70/2023), Sara3483 (student ID: PR92/2022)

**Specification requirements:** AUT-01 (create and edit drafts), AUT-06 (templates for quick task creation)

## Responsibilities and boundaries

- **Processes and user scenarios:**
  - A teacher lists the built-in laboratory templates and creates a draft from one; the copy gets a new ID and the template is never changed (AUT-06, exposed over HTTP).
  - An authorized author creates, lists, reads and edits their own drafts through HTTP endpoints (AUT-01). Editing is allowed only in the Draft state and requires the expected version.
  - Part of UC-03 (teacher publishes a laboratory): this component owns the editable working copy that later validation and publication read.
- **Contracts with other modules:**
  - `IAccessDecision`, `IActionCatalog`, `IAccessPolicyRegistry` (Platform.Access): every endpoint asks the platform for a decision first. The actions `authoring.template.list`, `authoring.template.copy`, `authoring.draft.create`, `authoring.draft.read`, `authoring.draft.list` and `authoring.draft.edit` are registered at start-up with one policy; anything unregistered is denied by default.
  - `IRequestSubjectResolver` (Platform.Identity): who the caller is. The owner of a new draft always comes from here, never from the request.
  - `IAuthorDirectory` (this module's port): "may this account author?". Temporary configuration-backed implementation until the ACC modules publish course roles.
  - REV-05 confirms that editing the working definition does not overwrite an approved publication snapshot (`StoredPublicationTests`). ATT still needs to confirm that started attempts remain bound to immutable revisions.
  - Publication (REV-01/REV-02) will read draft content through this module. Not implemented here.
- **Implementation status:**
  - Implemented and tested: `LabContent`, `LabDraft`, `LabTemplate`, `DraftService`, `TemplateCatalogService`, built-in templates, optimistic concurrency, Access policy and registration, the template endpoints (list, copy) and the draft endpoints (create, list, read, edit with an owner check), a stable `LabId` for every draft, PostgreSQL draft repository with migrations (in-memory store remains the fallback when no connection string is configured), and error handling with the Result pattern instead of exceptions.
  - Shared laboratory identity: LAB’s `Laboratory.Id` is the platform-wide laboratory ID. Authoring requires an existing Laboratory.Id when creating a draft or copying a template. LAB reports that LabVisibility uses the same ID; REV stores the laboratory ID in `ReviewDefinitions.LaboratoryId` and `ReviewOperations.LaboratoryId`.
  - Still open: direct confirmation from the LabVisibility owners, if not yet recorded; ATT confirmation that started attempts remain bound to immutable revisions; and frontend support for sending `labId`.
  - Planned, not implemented: audit events, course-role backed author check, course binding (LAB-03), structured steps (AUT-02), parameter validation (AUT-03).

## Endpoints

| Method and path | Success | Errors |
| --- | --- | --- |
| `GET /api/authoring/templates` | `200` `{ templates: [{ id, name, title, goal, type }], correlationId }` | `401 unauthenticated`, `403 forbidden` |
| `POST /api/authoring/templates/{templateId}/drafts` body `{ labId }` | `201` draft | `401 unauthenticated`, `403 forbidden`, `404 template_not_found`, `404 laboratory_not_found`, `409 conflict`, `400 invalid_request` |
| `POST /api/authoring/drafts` body `{ labId, title, goal, type }` | `201` draft | `400 invalid_request`, `401 unauthenticated`, `403 forbidden`, `404 laboratory_not_found`, `409 conflict` |
| `GET /api/authoring/drafts` | `200` `{ drafts: [draft], correlationId }`, only the caller's drafts | `401 unauthenticated`, `403 forbidden` |
| `GET /api/authoring/drafts/{draftId}` | `200` draft | `401 unauthenticated`, `403 forbidden`, `404 draft_not_found` |
| `PUT /api/authoring/drafts/{draftId}` | `200` draft | `400 invalid_request`, `401 unauthenticated`, `403 forbidden`, `404 draft_not_found`, `409 conflict`, `409 draft_not_editable` |

A draft is `{ id, labId, sourceTemplateId, ownerId, status, version, title, goal, type, correlationId }`. Requests with a body (`POST`, `PUT`) also need the session-bound CSRF token. Details, request bodies and the meaning of each status are in the section "AUT-01 HTTP API" below.

Errors have the shape `{ error, correlationId }` and never contain internal details. A template or draft id that is not a GUID does not match the route (`404`).

## Component architecture

```mermaid
flowchart LR
  C[Client] --> EP[AuthoringEndpoints in Platform.Api]
  EP --> RES[[IRequestSubjectResolver]]
  EP --> ACC[[IAccessDecision - Platform.Access]]
  ACC --> POL[AuthoringAuthorPolicy]
  POL --> DIR[[IAuthorDirectory]]
  DIR -. temporary .-> CFG[(Authoring:AuthorAccountIds)]
  DIR -. planned .-> ROLES[Course roles - ACC modules]
  EP --> SVC[DraftService / TemplateCatalogService]
  SVC -->|check again| AAC[[IAuthoringAccess]]
  SVC --> DOM[LabDraft / LabContent / LabTemplate]
  SVC --> TR[[ITemplateRepository]]
  TR --> BT[Built-in templates - read-only]
  SVC --> DR[[IDraftRepository]]
  DR -->|ConnectionStrings:Authoring set| PG[PostgresDraftRepository]
  PG --> DB[(PostgreSQL schema authoring_drafts)]
  DR -.->|no connection string: dev and tests| MEM[InMemoryDraftStore]
```

Layers inside `backend/Platform.Authoring`: `Domain` (rules, no dependencies), `Application` (use cases, ports, access policy), `Infrastructure` (adapters: built-in templates, in-memory store, `Persistence/` with the PostgreSQL repository and migrations, configuration-backed author directory), `Composition` (`AddAuthoring()`, `AddAuthoringPersistence()` and `RegisterAuthoringAccess()`, called from `Program.cs`). The HTTP layer lives in `backend/Platform.Api/Endpoints/AuthoringEndpoints.cs`, next to the identity endpoints.

## Data flow diagram

```mermaid
flowchart LR
  T[Teacher] -->|GET templates / POST copy| API[Authoring endpoints]
  API --> P1((Identify caller))
  P1 --> P2((Access decision by platform policy))
  P2 -->|deny: 401 or 403| API
  P2 -->|allow| P3((Use case: check again, validate, apply))
  P3 -->|read| TS[(Built-in templates, read-only)]
  P3 -->|add| DS[(Drafts, PostgreSQL authoring_drafts)]
  P3 -->|result or error code| API
  API -->|JSON with correlation id| T
  DS -. "published later as immutable revision (REV-01)" .-> RV[(Revisions - other component)]
```

Trust boundary: everything left of the API is untrusted. The caller identity is resolved on the server, the platform access decision runs before any data is read or changed, and the use case checks authorization again (defence in depth).

**Implemented vs planned:** the whole flow above is implemented and tested with the real Access module; drafts are stored in PostgreSQL when `ConnectionStrings:Authoring` is set (in memory otherwise). The link to revisions and audit events are planned.

## Persistence (KT2)

- **Where:** table `authoring_drafts.drafts` (id, lab id, owner, source template, status, title, goal, lab type, version). The schema is separate from `authoring`, which belongs to Platform.LaboratoryPersistence together with its own `__EFMigrationsHistory` table. Templates are built in and are not stored.
- **Identifiers:**
  - `Id` is the draft ID. LabId is the existing LAB `Laboratory.Id`: LAB creates the laboratory first, and Authoring stores that ID when creating a draft or copying a template. It is unique and remains unchanged when the draft is edited.
  - Revisions, publication and visibility should refer to the laboratory by `LabId`, not by the draft `Id`. REV uses the laboratory ID in `ReviewDefinitions.LaboratoryId` and `ReviewOperations.LaboratoryId`. LAB reports that LabVisibility uses the same ID. See issue 405 for the cross-module decision and confirmations.
  - Today no revision or attempt points to a draft (attempts are bound to a published revision, REV-03), so editing or saving a draft cannot change a revision or an attempt. To be confirmed with the REV team.
- **Repository operations (agreed with the API part):** `AddAsync` (create, also for a template copy), `GetAsync` (details), `ListByOwnerAsync` (the caller's own drafts, ordered by id so the order is the same on every call) and `SaveAsync` (edit with version check). The owner filter is always the authenticated caller; the service additionally hides other authors' drafts behind `NOT_FOUND`.
- **Concurrency:** a save is one conditional `UPDATE ... WHERE id AND version = previous`. A stale or simultaneous second edit changes no row and gives `CONFLICT`; a missing draft gives `NOT_FOUND`. A duplicate id gives `CONFLICT` and never overwrites: the insert is `INSERT ... ON CONFLICT DO NOTHING`, and zero rows inserted means the id (or lab id) already exists, so no exception is thrown or caught.
- **Errors without exceptions (Result pattern):** the module does not use `Exception` for expected failures. Every operation that can fail returns `AuthoringResult<T>` (or the value-less `AuthoringResult`) with `Success` or `Failure(code)`: `LabContent.Create`, `LabDraft.Create/Rehydrate/Edit`, `LabTemplate.Create/CreateDraft`, the `IDraftRepository` operations, `DraftService` and `TemplateCatalogService`. The codes in `AuthoringErrorCodes` and the HTTP statuses and error bodies of the API did not change; `AuthoringEndpoints` maps a failure code to a status in one place (`MapError`). A stored row that is not a valid draft comes back as a failure (and `500 internal_error` on the draft routes), not as a thrown exception. Not covered by this rule: exceptions thrown by the framework itself (for example a lost database connection) and the start-up configuration checks, which stop the application before it serves requests.
- **Integrity:** rows are rebuilt through the domain factories, so a corrupted row cannot produce an invalid draft. The row holds no credentials, tokens or student answers.
- **Existing data:** migration `AddDraftLabId` adds `LabId` as nullable, gives every existing draft its own `gen_random_uuid()` (PostgreSQL 13 or newer), then makes the column required and unique. Titles, content, owners and versions are unchanged. This migration predates the shared-ID decision. Its generated IDs do not correspond to LAB laboratories; pre-integration drafts are treated as development data and are not migrated, as described under “Old drafts” below. `MigrationUpgradeTests` proves it in a throw-away database: three drafts stored with the first migration only come out with their data and three different lab ids.
- **Running the database (development):**
  ```powershell
  docker run -d --name authoring-pg -e POSTGRES_PASSWORD=dev -e POSTGRES_DB=securitylab -p 5433:5432 postgres:17
  $env:ConnectionStrings__Authoring = "Host=localhost;Port=5433;Database=securitylab;Username=postgres;Password=dev"
  $env:Authoring__MigrateOnStartup = "true"   # first run only: creates the authoring_drafts schema
  cd backend/Platform.Api
  dotnet run --urls http://localhost:5080
  ```
  With `Authoring:MigrateOnStartup=true` (Development) the API creates or upgrades the `authoring_drafts` schema at start-up; without the flag nothing is migrated automatically, because `ConnectionStrings:Authoring` is shared with the Laboratories persistence, whose tests use `EnsureCreated` and would find the database already "in use". The same can be done explicitly with `dotnet ef database update --project backend/Platform.Authoring` (with `AUTHORING_MIGRATION_CONNECTION_STRING` set). Without `ConnectionStrings:Authoring` the in-memory store is used and drafts disappear when the API stops. `docker rm -f authoring-pg` removes the test database.
- **Migration:** `dotnet ef migrations add <Name> --project backend/Platform.Authoring --output-dir Infrastructure/Persistence/Migrations` with `AUTHORING_MIGRATION_CONNECTION_STRING` set (not committed). Migration is an explicit operation, or opt-in at start-up with `Authoring:MigrateOnStartup=true` (`AuthoringPersistenceExtensions.MigrateAuthoringDatabaseAsync`).
- **Configuration:** `ConnectionStrings:Authoring` (user secrets or environment variable `ConnectionStrings__Authoring`, never in Git).

## Security requirements

- **Server-side access checks:**
  - Deny by default: an action that is not registered, or an account that is not active, is denied by the Access module. Only accounts on the author list pass the policy.
  - No session gives `401`; a signed-in non-author, a blocked or archived account, or a subject id that is not a GUID gives `403`.
  - Outside the Development environment no subject resolver identifies anyone yet, so every request is `401` (fails closed).
  - Inside the use cases, every action (list and copy templates, create, list, read and edit a draft) is allowed only for authors. Reading and editing also check ownership in `DraftService`: for an author, a draft that belongs to someone else and a draft that does not exist give the same `404 draft_not_found`, so ids cannot be probed. An account that is not an author is stopped earlier by the access check (`403`).
- **Input validation and sensitive data:**
  - `LabContent` is immutable and always valid: title 1–120 characters without control characters, goal up to 2000 characters, defined lab type. Setters are private, so `with` expressions cannot bypass validation.
  - The template-copy endpoint accepts only `labId`. The server assigns the new draft ID and owner, copies the content from the template, and checks through `ILaboratoryDirectory` that the caller may author for the existing laboratory before storing the draft.
  - Drafts and templates hold no secrets. Evaluator keys and correct answers are not part of this component (AUT-04 is separate).
- **Negative scenarios (all covered by tests):**
  - No session, student, blocked or archived account, or a non-GUID subject lists or copies a template: denied, nothing stored.
  - Unknown template: `404`, nothing stored. Every error carries a correlation id and no internal details.
  - A host where the policy was never registered denies the request (deny by default).
  - Another author edits a draft: denied, draft unchanged. A stale edit gives `CONFLICT`. An *In review* draft gives `DRAFT_NOT_EDITABLE`.
  - Template ID reused as a draft ID is rejected; editing a copy leaves the template unchanged.

## Acceptance criteria mapping

| Requirement | Minimum acceptance criterion | Where it is tested |
| --- | --- | --- |
| AUT-01 | An unpublished draft can be changed without affecting existing attempts | `LabDraftTests`, `LabIdTests`, `DraftServiceTests`, `AuthoringHttpTests` (HTTP, owner check, stale version, non-editable draft), `PostgresDraftRepositoryTests` (storage) |
| AUT-06 | A copy of a template has a new ID and does not modify the source template | `LabTemplateTests`, `DraftServiceTests`, `AuthoringEndpointsTests` (HTTP boundary) |
- The AUT-01 tests cover draft isolation, editing, ownership and persistence. Confirmation from ATT is still required before claiming that started attempts remain bound to immutable revisions

## How to try it (development)

The Development environment identifies the caller from the configuration key `Identity:DevSubjectId`; `appsettings.Development.json` lists the author account in `Authoring:AuthorAccountIds`. Start the API, then call the endpoints from a second terminal (PowerShell):

```powershell
$env:Identity__DevSubjectId = "11111111-1111-1111-1111-111111111111"   # an author
cd backend/Platform.Api
dotnet run --urls http://localhost:5080
```
```powershell
curl.exe -i http://localhost:5080/api/authoring/templates
$t = "a1000000-0000-4000-8000-000000000001"
# labId must be the id of a laboratory you created in LAB (POST /api/laboratories)
curl.exe -i -X POST "http://localhost:5080/api/authoring/templates/$t/drafts" -H "Content-Type: application/json" -d "{\"labId\":\"<laboratory id>\"}"
```
Stop the API (`Ctrl+C`) and restart it with `"22222222-2222-2222-2222-222222222222"` (a student) to see `403`, or with `Remove-Item Env:Identity__DevSubjectId` to see `401`.

## Evidence of work

- **Changed files / commit / pull request:** `backend/Platform.Authoring`, `backend/Platform.Authoring.Tests`, `backend/Platform.Api/Endpoints/AuthoringEndpoints.cs`, three wiring lines in `backend/Platform.Api/Program.cs`, the project reference and the development settings; this document.
- **Run instructions:** `dotnet test backend/Platform.Authoring.Tests/Platform.Authoring.Tests.csproj --configuration Release` (or `dotnet test backend/SecurityLab.slnx`).
- **Tests and results:** 98 NUnit test cases: 89 without a database (content validation, draft rules, template copy, use cases, author directory, policy, access check, in-memory store, DI validation, and the endpoint boundary with the real Access module) and 9 storage tests in `Persistence/PostgresDraftRepositoryTests.cs` that run only when `AUTHORING_TEST_CONNECTION_STRING` points to a PostgreSQL (otherwise skipped). Run on 2026-11-29 with PostgreSQL, together with the draft endpoint tests of the API part: total 134, failed 0, succeeded 134, skipped 0. The storage tests added in KT2 cover lab id (stored, kept through edits, unique, different for every template copy), listing by owner, persistence after the connection pool is cleared, and the upgrade of existing data.
- **Running the storage tests:**
  ```powershell
  docker run -d --name authoring-pg -e POSTGRES_PASSWORD=dev -e POSTGRES_DB=securitylab -p 5433:5432 postgres:17
  $env:AUTHORING_TEST_CONNECTION_STRING = "Host=localhost;Port=5433;Database=securitylab;Username=postgres;Password=dev"
  dotnet test backend/Platform.Authoring.Tests/Platform.Authoring.Tests.csproj --configuration Release
  ```
- **Dependencies on other components:**
  - Platform.Access (decision, catalog, policy registry): in use.
  - Identity (`IRequestSubjectResolver`, real sessions): development subject only; a real login replaces it without changing this component.
  - ACC modules (course roles): replace `ConfigAuthorDirectory`.
  - Audit: no authoring events yet.
  - AUT-01 backend: done (draft create, list, read and edit endpoints with the owner check).
  - Revisions (REV): consumer of draft content.
- **Next steps:** confirm the `LabId` = `Laboratory.Id` agreement with REV and LabVisibility (the Authoring side is done, see "LabId = Laboratory.Id"); audit events; course-role author check; AUT-02/AUT-03 content (steps, parameters); hand-off of draft content to REV-01/REV-02.

## AUT-01 HTTP API update — 2026-11-29

### Implemented endpoints

All endpoints require a valid session and authoring rights.
POST and PUT requests also require session-bound CSRF protection.

| Method and path | Successful response |
| --- | --- |
| `POST /api/authoring/drafts` | `201` with the created draft |
| `GET /api/authoring/drafts` | `200` with `{ drafts, correlationId }`; only the caller's drafts |
| `GET /api/authoring/drafts/{draftId}` | `200` with the caller's draft |
| `PUT /api/authoring/drafts/{draftId}` | `200` with the updated draft |

Create request:

```json
{
  "labId": "<existing LAB `laboratoryId`>",
  "title": "Access control laboratory",
  "goal": "Practice ownership checks",
  "type": "AccessControl"
}
```

Update request:

```json
{
  "title": "Updated laboratory",
  "goal": "Practice ownership and authorization",
  "type": "AccessControl",
  "expectedVersion": 1
}
```

Draft responses contain:
`id`, `labId`, `sourceTemplateId`, `ownerId`, `status`, `version`,
`title`, `goal`, `type` and `correlationId`.

The shared draft response also includes labId when copying a template.
LabId is assigned at creation and remains unchanged through edits.
Ownership comes from the validated session. Identifiers, ownership,
status and version cannot be assigned through these request models.

### Validation and errors

- Title is required, limited to 120 characters and cannot contain control characters.
- Goal is limited to 2000 characters and follows the existing domain validation.
- Type must be a defined LabType.
- ExpectedVersion must be at least 1 and match the stored version.
- Only drafts in the Draft state can be edited.
- Updates with identical content do not increment the version.

| Status | Meaning |
| --- | --- |
| `400` | Invalid content, type or expected version |
| `401` | Missing or invalid session |
| `403` | Missing authoring rights or invalid/missing CSRF protection |
| `404 draft_not_found` | Missing draft or a draft owned by another author |
| `409 conflict` | Version or repository conflict |
| `409 draft_not_editable` | Draft is not in the Draft state |
- A missing or empty `labId` returns 400 `invalid_request`
- An unknown laboratory or one the caller may not author for returns 404 `laboratory_not_found`
- A laboratory that already has a draft returns 409 `conflict`

Authoring endpoint errors use `{ error, correlationId }`.
Central authorization and other middleware may use their own error format.

### Architecture and security

HTTP endpoint → central authorization → DraftService → IDraftRepository.

ListByOwnerAsync filters drafts by the authenticated caller.
The service checks ownership before returning or editing an individual
draft. PostgreSQL saves check the previous version atomically.

HTTP tests cover successful operations, lists containing only the owner's
drafts, missing sessions, non-author access, foreign and missing drafts,
invalid input, stale versions, non-editable drafts and missing CSRF tokens.
Rejected updates are checked for unchanged stored content and identity.
Tests also verify labId in creation, template-copy and update responses.

HTTP tests using the isolated in-memory repository do not replace the
PostgreSQL persistence tests described above.

### Verification

Run the Authoring tests:

```powershell
dotnet test backend/Platform.Authoring.Tests/Platform.Authoring.Tests.csproj --configuration Release
```

Run the backend solution tests:

```powershell
dotnet test backend/SecurityLab.slnx --configuration Release
```

Result on 2026-12-04 (after the LabId = Laboratory.Id change, PostgreSQL running): `Platform.Authoring.Tests` total 169, failed 0, succeeded 169, skipped 0.

## LabId = Laboratory.Id (KT2)

The `labId` of a draft is the `Id` of the laboratory in LAB. The laboratory is created first in LAB; the draft is then created in Authoring *for that laboratory*. Revisions, publication and visibility refer to the laboratory by this id.

- **Request:** `labId` is required in `POST /api/authoring/drafts` and in the body of `POST /api/authoring/templates/{templateId}/drafts`. A missing or empty `labId` is `400 invalid_request`. This is a breaking change for clients: the template copy used to have no body.
- **Check through a port:** `DraftService` asks `ILaboratoryDirectory.CanAuthorAsync(actorId, labId)` before it stores anything. Authoring does not read LAB's tables or types. Authorization is still decided first.
- **Adapter:** `Platform.Api/Modules/Authoring/LaboratoryDirectoryAdapter` implements the port over `ILaboratoryRepository` and `ICourseMembership`. It reuses LAB's `LabRenamePolicy`: the caller must be a teacher of the laboratory's course and its creator. The course always comes from the stored laboratory, never from the request.
- **Errors:** an unknown laboratory and a laboratory the caller may not use both give `404 laboratory_not_found` (nothing reveals which laboratories exist). A laboratory that already has a draft gives `409 conflict`: the lab id is unique (unique index in PostgreSQL, same rule in the in-memory stores).
- **Lifetime:** the adapter may be scoped (PostgreSQL repository), so `DraftService` is now always scoped; Program.cs registers the adapter next to `AddAuthoring()`.
- **Old drafts:** drafts created before this change have random lab ids that match no laboratory. They are treated as development data and are not migrated. To clean a development database: `DELETE FROM authoring_drafts.drafts;`
- **Still open:** REV confirms that editing a draft never touches revisions or attempts; the frontend sends `labId` (`createDraftFromTemplate` and the create form).

Result on 2026-12-05:
- Latest run on 2026-12-05 with PostgreSQL configured: Platform.Authoring.Tests total 169, failed 0, succeeded 169, skipped 0