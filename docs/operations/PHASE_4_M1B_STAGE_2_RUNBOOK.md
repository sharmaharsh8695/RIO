# RIO - Phase 4 M1b Stage 2 Experience Persistence Runbook

Status: Stage 2 implemented and automated-tested; final persistence corrections applied 2026-12-19. Applies to immutable schema v2 only. Related documents: `docs/architecture/PHASE_4_SPECIFICATION.md` (§§5, 7-9, Appendix B), `docs/PHASE_4_M1B_STAGE_2_IMPLEMENTATION_REPORT.md`, `docs/DEVELOPMENT_STATUS.md`.

## 1. Scope

Stage 2 provides the application-owned `IExperienceStore` SQLite implementation (`src/Rio.Persistence/SqliteExperienceStore.cs`):

- Recording experiences with decisions, experience-owned follow-ups, same-scope entity links and same-scope artifact links.
- Task-idempotent creation with content-free audit events (`experience.created`, `experience.creation_attempt`, `experience.creation_retry`, `experience.identity_mismatch`).
- Scoped reads, non-unique objective-hash candidate lookup, and deterministic bounded search with continuation tokens bound to scope and filters.
- Transactional deletion of experience-owned rows with artifact/memory preservation, derived memory `source_deleted` marking, derived index cleanup, operation-ID tombstone idempotency and conflict auditing.

Not in Stage 2: runtime experience generation, experience IPC, UI, artifact operations, task lifecycle changes, schema v2 changes/migrations, embeddings/retrieval behavior or M2+ work.

## 2. Safety rules

- Never point tests, verification or the runbook at the owner's real RIO database or M0 backups (`%LOCALAPPDATA%\RIO\...`). Use disposable SQLite databases under the OS temp directory only.
- Do not create, modify or migrate schema v2 in any manual check. Stage 2 requires an existing v2 database; no migration path is added.
- Do not treat this runbook as permission to access the live database or run Stage 3+ work.
- Do not weaken credential screening, scope checks, exact-validation or content-free audit rules.
- Dispose of temporary databases only after each check is complete.

## 3. Verification procedure (disposable data only)

Commands from `D:\RIO`:

1. Focused experience persistence tests:

   `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-restore --filter "FullyQualifiedName~ExperienceStoreTests" -v minimal`

   Expected on 2026-12-19: 19 passed, 0 failed, 0 skipped.

2. Focused memory persistence tests (regression check):

   `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-restore --filter "FullyQualifiedName~MemoryStoreTests|FullyQualifiedName~MemoryPolicyTests" -v minimal`

   Expected on 2026-12-19: 87 passed, 0 failed, 0 skipped.

3. Full solution build:

   `dotnet build Rio.sln --no-restore -v minimal`

   Expected: build succeeded, 0 warnings, 0 errors.

4. Full solution tests:

   `dotnet test Rio.sln --no-build -v minimal`

   Expected on 2026-12-19: 326 passed, 0 failed, 2 skipped. Skips are the pre-existing opt-in live-model placeholder and the opt-in §11.8 real-database acceptance harness; neither is run by this procedure.

5. Whitespace check:

   `git diff --check`

   Expected: exit 0, no whitespace errors in modified/new files (pre-existing CRLF warnings may appear).

All Store tests build disposable v2 databases under the temp directory and remove them on disposal. No manual database file creation is required for the automated checks.

## 4. Operational behavior

### Record and idempotency

- `RecordAsync(draft, cancellationToken)` validates the draft through `ExperiencePolicy`, requires an existing `MemoryScopes` row for `draft.ScopeId`, validates same-scope existing entities/artifacts, and writes the experience, owned rows and content-free creation/attempt audits in one immediate transaction.
- `task_id` is unique (`UX_TaskExperiences_Task`). A retry for the same task returns the existing record across different attempt IDs and does not duplicate child rows or `experience.created`.
- An objective mismatch writes `experience.identity_mismatch` with expected/observed objective hashes and timestamp only; the original experience is not overwritten.
- A task identity that was deleted is retained through a `status='deleted'` row with content fields and derived hashes scrubbed (`objective=''`, `objective_hash=''`, `content_hash=''`, summaries/session/timestamps cleared). Calling `RecordAsync` with that `task_id` in the original scope throws `ExperienceDeletedException`; using it in another scope throws `ExperienceNotFoundException`. No new experience, creation event, retry diagnostic or mismatch audit is written.
- `objective_hash` is non-unique; `FindSimilarAsync` returns bounded candidates in the requested scope without merging or overwriting.

### Reads and search

- Reads/decisions/follow-ups require an existing scope; deleted rows are never returned.
- `SearchAsync` filters by scope (mandatory), optional outcome, same-scope entity, and created date range, orders deterministically, and applies bounded pagination.
- Continuation tokens are base64url store-issued payloads bound to scope and filter fingerprint; tampered, cross-scope or filter-mismatched tokens throw `ExperienceValidationException`.
- `AddDecisionAsync` and `AddFollowUpAsync` require an active in-scope experience; pending task steps are never auto-converted into follow-ups.

### Delete and conflict auditing

`DeleteAsync(experienceId, scopeId, operationId, reasonCode, cancellationToken)`:

1. Validates IDs/reason and opens an immediate transaction.
2. Computes tombstone ID `experience.delete:<operationId>` and checks for an existing `experience.deleted` audit row with that key.
3. If found with identical target experience, scope and reason, returns `AlreadyDeleted=true` with the original result without modifying the tombstone or data.
4. If found with any different parameter (experience ID, scope or reason code), writes a content-free `experience.delete_conflict` audit event under key `experience.delete_conflict:<operationId>:<fingerprint>`, where the fingerprint is `ExperiencePolicy.Hash` over length-delimited `experience-delete-request-v1;` plus operation ID, experience ID, scope ID and reason code. Details contain `classification=operation_id_conflict`, `operationId`, `experienceId`, `scopeId`, `tombstoneId`, `requestFingerprint` and `timestamp` only. It commits the audit and throws `ExperienceOperationIdConflictException`; the original deletion tombstone is unchanged.
5. Identical conflict retries reuse the deterministic event key (`INSERT OR IGNORE`) so they do not add duplicate audit rows. If conflict-audit insertion fails, the exception propagates and the transaction rolls back; the request never becomes a successful deletion.
6. For a new operation, requires the scope and a live in-scope experience, deletes owned decisions/follow-ups/entity/artifact links and experience-owned embeddings/FTS rows, scrubs the `TaskExperiences` row to `status='deleted'` with `objective=''`, `objective_hash=''`, `content_hash=''` and all summaries/session/timestamps cleared (keeping only logical identity and schema-required metadata), marks same-scope `source_kind='task_outcome'` memory whose `source_ref` is the task ID or experience ID as `source_state='source_deleted'`, runs `PRAGMA foreign_key_check`, inserts the content-free `experience.deleted` tombstone audit, and commits. Artifacts are not deleted; physical files are never accessed.

Audit detail restrictions: only opaque IDs, hashes, outcome wire values, reason/operation IDs, counts, timestamps, actor label and conflict classification. Objective text, summaries, decision/follow-up text, credentials, memory content and raw payloads are never logged or written to audit details. The original experience content hash is retained only in the intended content-free `experience.deleted` tombstone audit, never in the scrubbed deleted row or any other audit event.

## 5. Troubleshooting

| Symptom | Cause | Action |
| --- | --- | --- |
| `ExperienceDeletedException` on `RecordAsync` | The task ID belonged to a deleted experience (identity retained by design) | Do not recreate; use a distinct task ID or follow a separately approved correction process |
| `ExperienceNotFoundException` | Unknown scope, missing/cross-scope experience, or cross-scope task identity | Verify scope and IDs; never retry by widening scope |
| `ExperienceValidationException` | Invalid draft/IDs, credential-like text, oversized text, invalid entity/artifact scope, or bad continuation token | Correct input; tokens are store-issued and bound to scope/filter |
| `ExperienceOperationIdConflictException` | Reused deletion operation ID with different experience/scope/reason | Inspect the `experience.delete_conflict` audit by key; use a new operation ID for a distinct deletion |
| `SqliteException` on conflict audit | Database/trigger failure writing audit | Treat deletion as failed/rolled back; investigate without logging content or credentials |
| Search token rejected after filter change | Token bound to original filter fingerprint | Restart search without a token |

## 6. Remaining limitations

- No runtime generation or IPC surface is exposed in Stage 2; there is no manual end-to-end UI check.
- No edit/redaction/correction contract exists.
- Deleted task IDs cannot be reused because the scrubbed deleted row preserves uniqueness.
- Conflict audit event type `experience.delete_conflict` is implementation-defined because the specification requires conflict auditing without naming an event type.
- Heavy multi-process SQLite contention is not stress-tested; existing connection-timeout behavior applies.
