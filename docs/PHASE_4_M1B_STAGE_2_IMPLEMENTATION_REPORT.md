# RIO - Phase 4 M1b Stage 2 Implementation Report

Date: 2026-12-19
Milestone: Phase 4 M1b Stage 2 - SQLite experience persistence over immutable schema v2
Status: Stage 2 implemented and automated-tested with final persistence corrections. Remaining M1b work (runtime generation, IPC exposure, integration and owner acceptance) has not started.

## A. Summary

Stage 2 implements `IExperienceStore` in `Rio.Persistence.SqliteExperienceStore` using only the immutable Phase 4 schema v2 tables, columns, constraints and indexes. No schema or migration change was made.

Implemented behavior:

- Recording an experience with its decisions, experience-owned follow-ups, same-scope entity links and same-scope artifact links in one immediate transaction, plus deterministic content-free `experience.created:<task_id>` and attempt diagnostics.
- Same-`task_id` idempotency across differing attempt IDs, identity-mismatch auditing with hashes/timestamps only, and non-unique `objective_hash` candidate lookup without merging or overwriting.
- Existing-scope validation, strict scope filtering, deterministic search with bounded pagination and store-issued continuation tokens bound to scope and filter fingerprint.
- Transactional deletion of experience-owned decisions, follow-ups, entity links and artifact links; removal of experience-owned embeddings and FTS rows; preservation of artifacts and memory rows while marking derived same-scope `task_outcome` memory `source_deleted`; foreign-key verification; and a content-free `experience.delete:<operationId>` tombstone audit.
- Final correction (Finding 1): deletion retains the `TaskExperiences` row in place with `status='deleted'` and all user content fields and derived content hashes scrubbed (`objective=''`, `objective_hash=''`, `content_hash=''`, summaries/session/timestamps cleared, child rows removed). The unique `task_id` index therefore preserves deleted task identity, and `RecordAsync` rejects attempts to recreate that identity with `ExperienceDeletedException` before writing any diagnostic or creation event. The original `content_hash` remains only in the intended content-free `experience.deleted` tombstone audit, never in the deleted database row or any other audit event.
- Final correction (Finding 2): a reused deletion `operationId` with a different experience ID, scope or reason code is rejected with the existing `ExperienceOperationIdConflictException` and audited in the same transaction as `experience.delete_conflict` under the deterministic key `experience.delete_conflict:<operationId>:<requestFingerprint>`. Identical conflicting retries are idempotent; a conflict-audit failure propagates and rolls back, never becoming a successful deletion.

No runtime experience generation, IPC exposure, artifact behavior, UI, or later-stage contract was added.

## B. Files changed

Created in Stage 2:

- `src/Rio.Persistence/SqliteExperienceStore.cs` - SQLite implementation of `IExperienceStore`.
- `tests/Rio.Persistence.Tests/ExperienceStoreTests.cs` - disposable-SQLite experience persistence tests (19 tests).

Modified in Stage 2 and final corrections:

- `src/Rio.Persistence/Rio.Persistence.csproj` - project reference to `Rio.Experience`.
- `tests/Rio.Persistence.Tests/Rio.Persistence.Tests.csproj` - project reference to `Rio.Experience`.
- `src/Rio.Experience/ExperienceExceptions.cs` - added `ExperienceDeletedException`; preserved `ExperienceOperationIdConflictException`.
- `src/Rio.Experience/IExperienceStore.cs` - documented deleted-identity rejection, scrubbed deletion identity and conflict auditing.
- `docs/DEVELOPMENT_STATUS.md` - Stage 1-2 status, correction evidence and remaining limitations.
- `docs/PHASE_4_M1B_STAGE_2_IMPLEMENTATION_REPORT.md` - this report.
- `docs/operations/PHASE_4_M1B_STAGE_2_RUNBOOK.md` - disposable-database verification and operational notes.

Stage 1 files under `src/Rio.Experience/` (other than the two documentation/API additions above) and `tests/Rio.Experience.Tests/` were preserved. Existing user changes and untracked files were not reverted or cleaned.

## C. Features and requirements

| Requirement | Status |
| --- | --- |
| Implement `IExperienceStore` using immutable schema v2 only | Implemented and tested |
| Persist experiences, decisions, follow-ups, entity links and artifact links | Implemented and tested |
| One experience per `task_id`; same record/id returned across attempt IDs | Implemented and tested |
| Non-unique `objective_hash`; candidate lookup never merges/suppresses | Implemented and tested |
| Deterministic one-per-task `experience.created:<task_id>` audit; no experience content | Implemented and tested |
| Retry diagnostics and content-free `experience.identity_mismatch` audit | Implemented and tested |
| Validate existing scope; reject cross-scope reads/mutations | Implemented and tested |
| Require same-scope existing entities/artifacts; preserve artifacts; no artifact creation | Implemented and tested |
| Decisions/follow-ups persistence; no auto-conversion of pending task steps | Implemented and tested |
| Deterministic filtered search, bounded pagination, scope/filter-bound tokens | Implemented and tested |
| Transactional deletion of owned rows; preserve artifacts/memory; flag derived memory | Implemented and tested |
| Remove experience-owned embeddings/FTS rows in deletion transaction | Implemented and tested |
| Operation-ID idempotency and different-parameter rejection | Implemented and tested |
| Content-free deletion audit/tombstone; rollback on propagation failure | Implemented and tested |
| Finding 1: preserve deleted task identity without deleted content; reject recreation | Implemented and tested (content hashes scrubbed to empty strings; original content hash only in deletion tombstone audit) |
| Finding 2: audit deletion operation-ID conflicts transactionally/idempotently | Implemented and tested |
| Conflict-audit failure never becomes successful deletion | Implemented and tested |
| Cancellation and concurrent creation behavior | Pre-canceled creation and concurrent same-task creation tested; mid-flight cancellation and prolonged contention not separately tested |
| Schema/migration changes | None made; no schema change required |

## D. Dependencies

No packages were added, removed or changed. The only project-reference additions were `Rio.Experience` references from `Rio.Persistence` (needed to implement `IExperienceStore`) and from `Rio.Persistence.Tests` (needed to construct and validate experience contracts in tests).

## E. Environment/system changes

None. No repository-external database, live RIO database, backup, registry, service, firewall, environment variable or system setting was modified. All tests used disposable SQLite databases under the OS temp directory.

## F. Tests

Commands were executed from `D:\RIO` against the final working tree.

1. Focused experience persistence tests:
   - Command: `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-restore --filter "FullyQualifiedName~ExperienceStoreTests" -v minimal`
   - Result: 19 passed, 0 failed, 0 skipped.
2. Focused memory persistence tests:
   - Command: `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-restore --filter "FullyQualifiedName~MemoryStoreTests|FullyQualifiedName~MemoryPolicyTests" -v minimal`
   - Result: 87 passed, 0 failed, 0 skipped.
3. Full solution build:
   - Command: `dotnet build Rio.sln --no-restore -v minimal`
   - Result: Build succeeded, 0 warnings, 0 errors.
4. Full solution tests:
   - Command: `dotnet test Rio.sln --no-build -v minimal`
   - Result: 326 passed, 0 failed, 2 skipped.
   - Suites: Core 16 passed; Experience 33 passed; Agent 68 passed; Persistence 144 passed; Runtime integration 65 passed, 2 skipped.
   - Skipped: pre-existing opt-in live-model placeholder and opt-in §11.8 real-database acceptance harness.
5. Diff whitespace check:
   - Command: `git diff --check`
   - Result: exit 0; only pre-existing CRLF line-ending warnings, no whitespace errors in new or modified files.

New/updated automated coverage in `ExperienceStoreTests` includes:

- `DeletedTaskIdentityCannotBeRecreatedAndDeletedContentIsScrubbed`: deletes an experience, retries `RecordAsync` with the same `task_id` (throws `ExperienceDeletedException`) and cross-scope `task_id` (throws `ExperienceNotFoundException`), asserts the scrubbed deleted row has empty `objective`, `objective_hash` and `content_hash` and retains no summaries/session/timestamps/decisions/follow-ups, verifies the original content hash appears only in the intended `experience.deleted` tombstone audit and in no deleted row or other audit row, confirms no new experience or creation/retry/mismatch audit is produced, the deletion tombstone is unchanged, unrelated tasks still record normally, and deleted markers are absent from all audit rows.
- `DeletionConflictsAreAuditedIdempotentlyWithoutChangingTombstone`: reuses one operation ID with a different reason code, experience ID and scope; verifies each rejection is audited independently with only opaque IDs, a SHA-256 request fingerprint, timestamp and stable classification; asserts identical conflict retries are idempotent at a later clock time, the original tombstone and unrelated experience remain unchanged, and deleted content is absent from all audit rows.
- `DeletionConflictAuditFailureIsNotSilentlyIgnored`: forces a trigger failure on conflict audit insertion; verifies the exception propagates, the original tombstone/other experience remain unchanged, and no deletion succeeds.

Existing coverage retained includes all five outcomes, full relationships, idempotent retries and audit counts, identity mismatches, scope isolation, deterministic search/pagination/token rejection, non-unique objective lookup, decision/follow-up validation and pending-step non-conversion, derived-row deletion propagation, artifact preservation, rollback on propagation failure, credential screening, cancellation and concurrent same-task creation.

## G. Errors and fixes

- During Stage 2, test compilation failed with `CS0234`/`CS0246` because the persistence test project did not reference `Rio.Experience`; added the explicit project reference.
- During Stage 2 rollback-test addition, a placeholder assertion was replaced with a real assertion over `experience.deleted` audit rows.
- During final corrections, tests that expected physical removal of `TaskExperiences` were updated to expect one scrubbed `status='deleted'` row plus removal of owned child/derived rows; the deletion rollback trigger was updated from `BEFORE DELETE` to `BEFORE UPDATE OF status ... WHEN NEW.status='deleted'` to exercise the new final step.
- No unresolved build or test errors remain in the final state.

## H. Deviations

- Finding 1 resolves the deleted-identity requirement using the existing immutable schema mechanism: `TaskExperiences.status='deleted'` with the unique `UX_TaskExperiences_Task(task_id)` index retained while all content fields and owned rows are scrubbed/removed. This differs from the original Stage 2 physical row removal but requires no schema/migration change and retains no deleted content.
- No runtime/IPC/task-lifecycle changes were made.
- No commit or push was performed.

## I. Security and privacy review

Checked:

- SQL is parameterized or uses fixed allowlisted table names; scope predicates are applied to reads, searches and mutations.
- Deleted `TaskExperiences` rows retain only opaque IDs, the task identity, status, outcome enum, retention metadata and timestamps required by schema constraints; objective, objective hash, content hash, session ID, summaries, started/completed/verified timestamps, importance, sensitivity, trust and derived-stale flag are cleared and owned child rows are deleted. The original content hash remains only in the content-free `experience.deleted` tombstone audit; it is absent from the deleted database row and from all other audit events (asserted by tests).
- Conflict audit details contain only `classification`, `operationId`, `experienceId`, `scopeId`, `tombstoneId`, `requestFingerprint` and `timestamp`; no objective, summaries, decision/follow-up text, credentials or raw payloads.
- The conflict audit event key embeds only a validated bounded operation ID and a SHA-256 fingerprint; identical requests reuse the key and do not add duplicate rows.
- Deletion and conflict audit failures propagate as typed/database errors; transactions roll back rather than returning success.
- Artifacts are neither created nor deleted by experience operations; same-scope validation applies; memory content is preserved and only `source_state` is changed for matching derived rows.
- No logging, console output or credential-bearing diagnostics exist in the store.

Not checked:

- No live DB, real backup or M0 fixture database was accessed.
- No manual IPC/UI checks exist for this stage because no IPC/UI surface is added.
- No prolonged multi-process contention/soak testing was performed; existing SQLite connection timeout behavior is used.

## J. Manual black-box testing

None performed; Stage 2 adds no IPC/CLI surface. The owner can verify by reviewing the tests and executing the disposable-database procedure in `docs/operations/PHASE_4_M1B_STAGE_2_RUNBOOK.md`.

## K. Remaining work and risks

- Runtime terminal-experience generation, experience IPC, integration and owner acceptance remain M1b work and are not implemented or claimed here.
- No experience edit/redaction/correction contract exists in Stage 2; none was invented.
- Deletion now preserves task identity via a scrubbed `deleted` row, so a deleted `task_id` cannot be reused; this is intentional and tested.
- Conflict audit event type `experience.delete_conflict` is an implementation-defined content-free classification chosen because the specification requires auditing operation-ID conflicts but does not name an event type. Existing `ExperienceOperationIdConflictException` behavior is preserved.
- SQLite contention handling relies on existing database timeout conventions; heavy contention is not exhaustively tested.
- Derived memory linkage follows the documented convention `source_kind='task_outcome'` with `source_ref` equal to the task ID or experience ID in the same scope; other linkage conventions are not inferred.

## L. Final acceptance matrix

| Criterion | Result | Evidence |
| --- | --- | --- |
| Store implements `IExperienceStore` on immutable schema v2 without migration | Pass | Build/tests; no schema edits |
| Full draft and all five outcomes persist/read | Pass | Focused tests |
| One experience per task, idempotent retries, single creation audit | Pass | Focused tests |
| Identity mismatch content-free audit | Pass | Focused tests |
| Scope existence/isolation | Pass | Focused tests |
| Same-scope entity/artifact validation and artifact preservation | Pass | Focused tests |
| Deterministic search, filters, pagination and token binding | Pass | Focused tests |
| Non-unique objective-hash candidate lookup | Pass | Focused tests |
| Decisions/follow-ups persisted; pending steps not converted | Pass | Focused tests |
| Transactional deletion propagation, derived cleanup, audit and foreign keys | Pass | Focused tests |
| Deletion operation-ID idempotency and rejection | Pass | Focused tests |
| Finding 1: deleted task identity preserved and recreation rejected without content/audit duplication | Pass | Focused tests |
| Finding 2: operation-ID conflicts audited idempotently; tombstone unchanged; audit failure not silent | Pass | Focused tests |
| Full solution build and tests | Pass | 0 warnings/errors; 326 passed, 2 skipped |
| Mid-flight cancellation, prolonged contention stress | Not run | Not separately tested; noted limitation |
| Runtime generation/IPC/manual acceptance | Not in Stage 2 scope | Remaining M1b work |
