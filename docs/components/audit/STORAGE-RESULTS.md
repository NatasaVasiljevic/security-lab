# Audit storage results (#323, #336)

This change covers the internal PostgreSQL event store and row mapping. Public writer
contracts, event types, schema version, migrations and runtime permissions are unchanged.

- Append returns `Invalid` before SQL for a null record, an unsupported schema version
  or a record that fails the catalog validator. `AuditWriter` still validates public input
  first; its existing fallback maps internal storage failures to `Unavailable`.
- Read returns `Found`, `NotFound` or `Unavailable`. A damaged row is never treated as
  missing. Row mapping returns `AuditEventResult`, without carrying rejected data in a failure.
- Mapping rejects malformed/non-object JSON, non-string or null detail values, incomplete
  resources, invalid domain/catalog data and unsupported schema versions.
- A duplicate ID is `AlreadyPresent` only when the stored record was successfully mapped
  and has the same content. Different valid content is `Conflict`; a damaged stored record
  is `Unavailable`. Existing data is never repaired or overwritten during a retry.
- EF/Npgsql database and configuration failures return `Unavailable`. Caller cancellation
  propagates. No exception messages or stored details are copied into failure results.

The caller still owns a supplied PostgreSQL transaction and commits only after `IsRecorded`.
An unavailable result is not proof that an insert did not happen; retries retain the event ID.

## Verification

`AuditPersistenceMappingTests` covers damaged rows without a database.
`AuditStoreFailureTests` covers an unreachable database, invalid input and cancellation.
`PostgresAuditEventStoreTests` covers real PostgreSQL retries, conflicts, concurrent inserts,
rollback, catalog round trips and damaged rows. The damaged-row tests also require the real
transactional writer to return `Unavailable` and preserve the original row.

Run the full repository PostgreSQL verification from the root:

```powershell
pwsh ./scripts/audit/test-postgres.ps1
```

The internal `FindAsync` and `ToDomain` return types changed. Test callers must unwrap the
explicit result. In particular, the open T13 PR #269 must use `.ToDomain().StoredEvent()`
for its two valid-row snapshot projections when these changes are integrated.

Local verification, 2026-11-30, base main `4d741c28`:
- Release solution build: 0 errors; 15 pre-existing warnings in other test projects.
- Audit-only run using the existing disposable PostgreSQL setup: 511 passed, 0 failed,
  0 skipped. This includes 509 tests from this branch and two locally overlaid T13
  compatibility cases from #269; the T13 file is not part of this change.
- IDN-03 regression run: 41 passed, 0 failed, 0 skipped.
- Full solution tests were not rerun for this change; GitHub CI remains required.

Local TRX: `TestResults/audit-s09-ce558c7625314f26ad5416dd105e8127` and
`TestResults/storage336-identity` (ignored, not committed).
