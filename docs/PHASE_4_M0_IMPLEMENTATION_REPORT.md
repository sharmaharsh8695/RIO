# RIO Phase 4 M0 — Implementation Report

Date: 2026-12-12 (implementation); §11.8 real-copy acceptance executed 2026-12-13.
Scope: M0 only, as defined by `docs/architecture/PHASE_4_SPECIFICATION.md` revision 1.0 (§3.1, §11,
§15.1, §16.1, §17, Appendix A–D). No M1–M6 behavior, no IPC v2 operation and no live database
migration was implemented or executed.

## A. Summary

M0 is implemented in the existing `Rio.Core`, `Rio.Contracts`, `Rio.Persistence`,
`Rio.Transport.NamedPipes` and `Rio.Runtime` projects:

- A forward-only migration runner with `PRAGMA user_version`, an immutable v2 migration and
  `SchemaMigrations` audit records.
- Schema v2: the `Tasks` rebuild with `awaiting_approval`, `AuditEvents.event_key` plus a unique
  partial index, every Appendix A table/index created empty, FTS5 detection with a `SearchTerms`
  fallback, and `SearchIndex` when FTS5 is available.
- A SQLite online-backup service with independent reopen verification, exclusively created partial
  destinations and atomic never-overwrite placement, plus fail-closed startup.
- Journal-mode preservation for existing databases: v1 and v2 databases keep their recorded mode
  across ordinary startup, successful migration, rollback and interruption. Only a brand-new empty
  database is initialized in WAL mode, matching the pre-M0 runtime behavior.
- `IClock`/`IIdGenerator` abstractions with deterministic test implementations.
- Protocol version negotiation and disabled-by-default Phase 4 configuration sections.
- Automated migration, interruption, rollback, repeat, backup, SHM, corruption, busy and
  process-startup tests on temporary paths only.

The §11.8 acceptance procedure was executed on 2026-12-13 against a verified online backup of the
owner's real Phase 3 database, with every migration exercise on a fresh disposable copy. The final
run recorded 21/21 checks passed and the source database file remained byte-identical. The
stopped-host file-copy fallback was independently exercised on a disposable WAL copy and passed the
same v1 checks; it remains un-promoted, so the SQLite online backup API is still the only accepted
primary backup method. Details, including one sidecar deviation, are in §M.

## B. Files changed

Created:

- `src/Rio.Core/TimeAbstractions.cs` — `IClock`, `SystemClock`, `FixedClock`, `IIdGenerator`,
  `GuidIdGenerator`, `IncrementingIdGenerator`.
- `src/Rio.Persistence/AssemblyInfo.cs` — test visibility for fixture/schema helpers.
- `src/Rio.Persistence/SqliteDatabaseOptions.cs` — database path, automatic-migration policy,
  backup directory and clock; per-user backup path helper.
- `src/Rio.Persistence/MigrationContracts.cs` — `IMigrationRunner`, migration info/options/result,
  interruption stages.
- `src/Rio.Persistence/MigrationExceptions.cs` — sanitized refusal and failure exception types.
- `src/Rio.Persistence/SchemaV1.cs` — the immutable v1 schema used for fixtures and the fresh-v2
  bootstrap.
- `src/Rio.Persistence/SchemaV2.cs` — the single immutable v1→v2 migration, FTS5/fallback schema,
  checksum and audit record.
- `src/Rio.Persistence/DatabaseInventory.cs` — content-free baseline capture and verification of
  counts, task states, checkpoint JSON, foreign keys and key-column hashes.
- `src/Rio.Persistence/SqliteBackupService.cs` — online backup creation with exclusive partial-file
  reservation and atomic destination placement, plus backup verification.
- `src/Rio.Persistence/SqliteMigrationRunner.cs` — version detection, policy enforcement, backup,
  transaction, verification, rollback and retry behavior.
- `tests/Rio.Persistence.Tests/MigrationTestSupport.cs` — v1 fixture builder and temporary-path
  helpers.
- `tests/Rio.Persistence.Tests/SchemaMigrationTests.cs` — migration matrix, rebuild, interruption,
  repeat, FTS/fallback and audit-index tests.
- `tests/Rio.Persistence.Tests/BackupTests.cs` — online-backup consistency, SHM independence,
  tamper detection, existing-destination refusal, concurrent destination collision, failed-backup
  cleanliness and filename tests.
- `tests/Rio.Runtime.IntegrationTests/RealPhase3DatabaseCopyAcceptanceTests.cs` — opt-in §11.8
  harness (skipped unless `RIO_ACCEPTANCE_SOURCE` and `RIO_ACCEPTANCE_DIR` are set); read-only source
  baseline, verified online backup and 21 checks on disposable copies.
- `docs/operations/PHASE_4_M0_RUNBOOK.md` — backup paths, retention, verification and manual restore.
- `docs/PHASE_4_M0_IMPLEMENTATION_REPORT.md` — this report.

Modified:

- `src/Rio.Core/TaskState.cs` — added `AwaitingApproval` and the locked transition matrix entries.
- `src/Rio.Contracts/Protocol.cs` — supported-version boundary, operation advertisement,
  `unsupported_protocol`, and additive `health` fields.
- `src/Rio.Persistence/SqliteDatabase.cs` — delegates schema handling to the migration runner and
  preserves the existing ACL checks.
- `src/Rio.Persistence/SqliteTaskRepository.cs` — `awaiting_approval` state mapping.
- `src/Rio.Transport.NamedPipes/PipeProtocol.cs` — protocol negotiation error code.
- `src/Rio.Runtime/Program.cs` — reads migration/backup configuration and maps refusal to a
  sanitized exit code.
- `src/Rio.Runtime/RuntimeServices.cs` — logs migration versions, row counts and duration, maps
  `awaiting_approval`, advertises protocol information in `health`.
- `src/Rio.Runtime/appsettings.json` — migration/backup settings and disabled Phase 4 feature flags.
- `tests/Rio.Persistence.Tests/SqliteRepositoryTests.cs` — schema version expectation updated to v2;
  unversioned-database assertion accepts the specific exception subclass.
- `tests/Rio.Core.Tests/TaskStateTests.cs` — awaiting-approval transition and clock/ID tests.
- `tests/Rio.Runtime.IntegrationTests/NamedPipeServerTests.cs` — `unsupported_protocol` expectation
  and negotiation advertisement test.
- `tests/Rio.Runtime.IntegrationTests/RuntimeRequestHandlerTests.cs` — health protocol fields.
- `tests/Rio.Runtime.IntegrationTests/RuntimeProcessRecoveryTests.cs` — process-level
  `migration_required` refusal test.
- `docs/DEVELOPMENT_STATUS.md` — M0 status, evidence and pending limitations.

No files were deleted. No existing uncommitted/untracked work was discarded.

## C. Features and requirements

| Requirement | Status |
|---|---|
| Versioned, immutable, forward-only migrations | Implemented and tested (single `v2` migration; checksum recorded). |
| `SchemaMigrations` audit table | Implemented and tested. |
| Schema v2 / Appendix A tables and indexes, created empty | Implemented and tested for presence/emptiness. |
| `Tasks` rebuild with `awaiting_approval` | Implemented; rows/states/children/checkpoints/index preserved; tested. |
| `AuditEvents` event-key identity | Implemented with `event_key` and unique partial index; tested (null duplicates allowed, non-null duplicates rejected). |
| FTS5 detection and `SearchTerms` fallback | Implemented and tested both branches. |
| Online backup + independent verification | Implemented and tested, including a concurrent writer and SHM removal. |
| Fail-closed startup / `migration_required` | Implemented and tested at library and process level. |
| Empty DB created at current version | Implemented and tested. Newer, unversioned, corrupt and busy cases tested. |
| Interruption/rollback/retry | Implemented with injectable stages; all five stages tested with rollback and successful retry. |
| `IClock` / `IIdGenerator` | Implemented with deterministic tests. |
| Protocol negotiation foundation | Implemented and tested; v1 operation set unchanged. |
| Disabled-by-default Phase 4 configuration | Implemented in `appsettings.json`; no domain behavior consumes the flags yet. |
| Real-copy §11.8 acceptance | **Executed 2026-12-13; 21/21 checks passed; source unchanged.** |
| Stopped-host fallback | **Exercised on a disposable copy and passed; not promoted to a supported method.** |
| M1–M6 behavior, IPC v2, real capabilities | Not implemented (out of scope). |

## D. Dependencies

None added, removed or upgraded. No migration framework or ORM was introduced. Existing
`Microsoft.Data.Sqlite` provides both the online backup API and FTS5.

## E. Environment/system changes

None. No registry, service, driver, firewall, startup task, scheduled task, PATH, system-wide
environment variable or security setting was changed. No software was installed. No administrator
command was run.

## F. Tests

Executed on 2026-12-12 from `D:\RIO`:

1. `dotnet build Rio.sln -v minimal`
   - Result: succeeded, 0 warnings, 0 errors.
2. `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build -v minimal`
   - Result: 38 passed, 0 failed (29 original M0 tests plus 9 correction tests).
3. `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj -v minimal`
   - Result: 58 passed, 1 skipped (the existing opt-in live-model placeholder).
4. `dotnet test Rio.sln --no-build -v minimal`
   - Result: 180 passed, 1 skipped, 0 failed across Core (16), Agent (68), Persistence (38) and
     Runtime.IntegrationTests (58 passed + 1 skipped).

M0 coverage includes: empty database; populated v1 fixture with all eight v1 states; newer version;
unversioned non-empty; corrupt file; busy database; verified backup under a concurrent writer;
backup reopen/integrity/version/count/state/checkpoint/hash checks; SHM independence; tampered backup
rejection; existing-destination refusal with byte preservation; concurrent destination creation with
exactly one winner; failed backup leaving no destination or `.partial-` artifact; interruption before
backup, after backup, during the `Tasks` rebuild, before version write and after version write;
rollback and retry; repeated invocation; `Tasks` rebuild preservation; `awaiting_approval`;
`event_key` uniqueness; FTS5 and fallback schema; process-level startup refusal; v1 IPC compatibility
via the existing suite. Journal-mode coverage: a `DELETE`-mode v1 database is unchanged after a
refused migration (mode and file hash), keeps `DELETE` after a successful migration, and keeps
`DELETE` after injected failures before the backup, after the backup and during the `Tasks` rebuild;
an existing v2 database keeps its mode (both `DELETE` and `WAL`) across ordinary startup.

The default automated suite did not open or modify `%LOCALAPPDATA%\RIO\state.db` or any prior Phase 3
database; the opt-in acceptance harness is skipped unless its two environment variables are set. All
fixture and backup paths were temporary or explicitly supplied disposable paths. Process-level tests
start the real runtime, which acquires its existing per-user single-instance lock under
`%LOCALAPPDATA%\RIO`; that lock is not a database and no database is opened from that directory.

§11.8 acceptance execution (2026-12-13), opt-in harness:

1. `dotnet build tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj -v minimal`
   - Result: succeeded, 0 warnings, 0 errors.
2. `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build
   --filter "FullyQualifiedName~RealPhase3DatabaseCopyAcceptanceTests"` with
   `RIO_ACCEPTANCE_SOURCE=%LOCALAPPDATA%\RIO\state.db` and
   `RIO_ACCEPTANCE_DIR=%LOCALAPPDATA%\RIO\acceptance`.
   - Final authoritative run: 1 test passed, 21/21 checks passed, 0 failed, 0 not-run.
   - Earlier exploratory runs are retained: one 19-check run failed on a harness assertion (it
     expected the original task count after the IPC smoke test had legitimately added a task); a
     corrected 19-check run and a 20-check run passed before the after-backup interruption and
     stopped-host fallback cases were added. None of these runs touched the source database file.
3. `dotnet test Rio.sln -v minimal`
   - Result: 180 passed, 2 skipped, 0 failed (Core 16, Agent 68, Persistence 38,
     Runtime.IntegrationTests 58 passed + 2 skipped). The skips are the opt-in live model and this
     opt-in acceptance harness.

## G. Errors and fixes

- Initial migration tests failed because the fixture helper opened a missing file with
  `ReadWrite`; changed to `ReadWriteCreate`.
- A backup fixture inserted a second checkpoint for a task that completion already checkpointed;
  removed the duplicate insert.
- Interruption before/after the backup escaped as a raw exception, and same-timestamp retries
  collided with the retained backup. Backup-stage interruptions are now wrapped as sanitized
  migration failures, and backup filenames get a numeric suffix only on collision; existing backups
  are never overwritten.
- The existing unversioned-database test expected the exact base exception; updated to accept the
  more specific `UnversionedDatabaseException`.
- The existing protocol test expected `unsupported_version`; the locked specification requires
  `unsupported_protocol`, so the server and test were updated.
- Independent review found that the runner switched existing databases to WAL before backup and on
  every v2 startup. Those calls were removed; only a brand-new empty database is initialized in WAL.
- The first exclusive-reservation implementation kept the write handle open while hashing the
  completed partial file, which conflicted with `File.OpenRead` on Windows. The reservation handle is
  now released before hashing; the exclusive partial name and atomic `File.Move(overwrite: false)`
  still guarantee no overwrite.
- The first acceptance run's post-IPC inventory check incorrectly expected the original `Tasks`
  count after the smoke test had legitimately added one task. The check now asserts v2 integrity,
  one migration record and `Tasks + 1`; this was a harness defect, not a product defect.
- The first read-only open of the WAL-format source created `state.db-wal` (0 bytes) and
  `state.db-shm`. The source database file itself was unchanged. The harness now records sidecars and
  fails only if a non-empty WAL appears; it does not delete the sidecars.

No unresolved build or test failure remains.

## H. Deviations

- The specification names only `event_key` as an additive `AuditEvents` column even though it says
  "columns". `event_key` and its unique partial index were implemented; no unspecified audit column
  was invented.
- A freshly created empty database is bootstrapped through the v1 definitions and v2 migration in
  one transaction, then committed at v2. `SchemaMigrations` is empty because no migration from an
  existing database occurred.
- On a same-millisecond filename collision, the runner appends `-1`, `-2`, … rather than overwriting
  or failing. This preserves the documented name shape and the never-overwrite rule.
- Existing v1/v2 databases keep their journal mode. A fresh empty database is created in WAL mode,
  which matches the pre-M0 Phase 1 runtime behavior; this choice is applied only at creation and is
  never used to change an existing database.
- The stopped-host fallback was not promoted to a supported backup method. It was independently
  exercised on a disposable v1 WAL copy (main file plus non-empty `-wal`, no `-shm`) and passed the
  same integrity, version, count, state, checkpoint and foreign-key checks, then migrated to v2. That
  exercise does not change the product's primary method, which remains the SQLite online backup API.
- The first read-only open of the WAL-format source created a 0-byte `state.db-wal` and a 32,768-byte
  `state.db-shm` beside the source. The original database file was not written (SHA-256, size and
  mtime unchanged) and no committed data exists in the WAL. The sidecars are retained; removal is an
  owner decision after confirming the host is stopped.
- The current runtime has no v2 operations, so `Protocol.Version`, the supported range and the
  advertised operation list all remain v1-only. This is the negotiation foundation, not IPC v2.

## I. Security and privacy review

- Startup/refusal messages contain versions or error categories only. The process test verifies the
  database path is not printed.
- Migration/backup logs contain versions, row counts, duration and a backup-retained boolean; no task content,
  prompts, checkpoint bodies or audit details.
- Baseline and verification hashes are computed in memory; only hashes are retained.
- Backup files use the existing per-user ACL checks; both the directory and file are verified.
  Existing ACLs are never repaired.
- Tests used temporary paths and disposable fixtures only. The opt-in §11.8 harness opened the
  authorized `%LOCALAPPDATA%\RIO\state.db` read-only for baseline and online backup, and every write,
  migration, interruption, restore and IPC exercise used a disposable copy. The source file was
  never migrated or opened for writing. Process-level tests acquire the runtime's existing per-user
  single-instance lock under `%LOCALAPPDATA%\RIO`; that lock file is not a database and is unrelated
  to `state.db`.
- The acceptance report records only versions, sizes, path category, hashes, requested counts, state
  names and check identifiers. No task text, prompts, messages, checkpoint bodies, audit details or
  other content is recorded in the report or the JSON artifacts.
- Not checked: cross-account access, encryption at rest, and real-data behavior; these are outside
  M0 or remain owner decisions.

## J. Manual black-box testing

No live/manual owner procedure was run against the source database. The automated process test
`HostRefusesAVersionOneDatabaseWhenAutoApplyIsDisabled` starts the real runtime against a temporary v1
fixture with `Migration:AutoApply` unset and verifies exit code `3`, the sanitized
`migration_required` message, no path disclosure, and an unchanged `user_version=1`.

The §11.8 procedure was executed on 2026-12-13 against a verified copy of the real Phase 3 database.
It included normal migration, all five interruption points, rollback/retry, restore, repeated
invocation, v1 IPC health/submit/get/cancel, newer-version refusal, journal-mode preservation, backup
no-overwrite and a stopped-host file copy. See §M for results.

## K. Remaining work and risks

- The §11.8 procedure passed on the accepted copy, but a live migration of the owner's database
  still requires the separately approved procedure; the acceptance does not authorize it.
- The stopped-host file-copy fallback passed a disposable-copy exercise but is not a supported
  primary backup method; the online backup API remains the only accepted path.
- `Migration:AutoApply=true` on a real database still requires the separately approved procedure;
  enabling the flag is not itself authorization.
- Busy/corrupt databases fail closed but were tested only with synthetic conditions.
- The source directory now contains ephemeral `state.db-wal` (0 bytes) and `state.db-shm` created by
  the first read-only WAL open. They contain no committed data; the owner may remove them after
  confirming the host is stopped.
- No backup is deleted automatically; an owner must manage retention and archives.
- M1–M6 remain unimplemented; the feature flags are inert placeholders.

## L. Final acceptance matrix (§16.1 exit criteria)

| # | Criterion | Result | Evidence |
|---|---|---|---|
| 1 | Solution builds with 0 warnings/errors; existing suite green | Pass | Build + 180 passed, 2 skipped on 2026-12-13. |
| 2 | v1→v2, rollback, interruption and repeat tests pass on fixtures | Pass | Persistence suite (38 tests); interruption theory across five stages. |
| 3 | §11.8 on a verified copy of a real Phase 3 database; source unchanged | **Pass** | 21/21 checks on 2026-12-13; source SHA-256, size and mtime unchanged; see §M. |
| 4 | Online API backup reopens with integrity, version, counts, states, checkpoints; SHM-independent | Pass (fixtures) | `BackupTests` and migration backup verification. |
| 5 | Stopped-host fallback passes independently, or documented unsupported | Pass (disposable copy); not promoted | Main file + non-empty `-wal`, no `-shm`; v1 checks and v2 migration passed. Runbook §6. |
| 6 | `Tasks` rebuild preserves task/agent history | Pass (fixtures) | Baseline comparison of rows, states, steps, audit, checkpoints, indexes. |
| 7 | `Migration:AutoApply=false`; no live database modified | Pass | Default config; refusal/fresh tests; process test. |
| 8 | Backup paths, retention and manual restore documented | Pass | `docs/operations/PHASE_4_M0_RUNBOOK.md`. |
| 9 | No domain behavior enabled | Pass | Feature flags `false`; no M1–M6 code or IPC v2 operation. |

## M. §11.8 real Phase 3 database-copy acceptance evidence (2026-12-13)

### M.1 Source and preflight

- Source: `%LOCALAPPDATA%\RIO\state.db` (read-only evidence only). The RIO runtime was confirmed
  stopped before the procedure. Later `dotnet` processes were persistent MSBuild node-reuse servers,
  not RIO hosts.
- Version: `PRAGMA user_version = 1`; journal mode `wal`; integrity `ok`; foreign-key violations `0`;
  `SchemaMigrations` table absent. Length 77,824 bytes; creation
  `2026-12-08T10:09:17.2594299Z`; last write `2026-12-08T10:14:30.7256551Z`; SHA-256
  `7be6523d647b01efa7b8ed49a25f59344f4c51f372d96434a926643dc45330e9`.
- Content-free baseline counts: `Sessions 1`, `Tasks 1`, `Messages 1`, `TaskSteps 0`,
  `Checkpoints 1`, `StateTransitions 3`, `AuditEvents 3`; task states `failed 1`; checkpoint JSON
  parseable; one checkpoint row; three audit rows.

### M.2 Backup creation and independent verification

- Primary method: `SqliteBackupService.CreateConsistentBackupAsync`, which opens the source
  `ReadOnly` and uses the SQLite online backup API. Backup files were written under
  `%LOCALAPPDATA%\RIO\acceptance` (owner/SYSTEM/Administrators only), via an exclusive
  `.partial-<guid>` sibling and an atomic no-overwrite move.
- Final authoritative backup: `state-v1-20261213T041149117Z.db`, 77,824 bytes, SHA-256
  `f7b4d63cea7683e1ec3522989490ffe04cf8b183ca945a9ff97361f8b97784f6`.
- Three earlier verified backups from exploratory runs are retained with the same size/hash:
  `state-v1-20261212T130300754Z.db`, `state-v1-20261212T130645838Z.db` and
  `state-v1-20261213T040940895Z.db`. No backup or `.partial-` artifact was deleted.
- Verification: reopened independently with `VerifyBackupAsync`; `integrity_check=ok`, expected
  `user_version=1`, per-table counts, task states, checkpoint JSON, foreign keys and key-column
  hashes all matched the baseline.

### M.3 Final acceptance checks

All rows are from `acceptance-results-20261213T041149117Z.json`; 21 passed, 0 failed, 0 not-run.

| # | Check | Result | Recorded evidence |
|---|---|---|---|
| 1 | Source preflight | Pass | v1, WAL, integrity ok, 0 FK violations, no migration table |
| 2 | Verified online backup | Pass | 77,824 bytes; hash above; reopen verification passed |
| 3 | Normal v1→v2 migration | Pass | `user_version=2`; journal mode preserved (`delete`); counts preserved |
| 4 | Data/identifier preservation | Pass | All Phase 1 counts and key-column hashes match |
| 5 | Task states/child relationships | Pass | States and step-status distribution match; no orphan child rows |
| 6 | Checkpoint/audit preservation | Pass | 1 checkpoint, 3 audit events, JSON parseable, row hashes match |
| 7 | Foreign-key/integrity | Pass | `foreign_key_check` empty; `integrity_check=ok` |
| 8 | Schema/migration audit | Pass | v2 record/checksum correct; `awaiting_approval` and `event_key` index present |
| 9 | Repeated invocation | Pass | Second run was a no-op; counts, version record and backup set unchanged |
| 10 | Interruption before backup | Pass | Clean rollback; no backup retained; retry succeeded |
| 11 | Interruption after backup | Pass | Clean rollback; verified backup retained; retry succeeded |
| 12 | Interruption during `Tasks` rebuild | Pass | Clean rollback; verified backup retained; retry succeeded |
| 13 | Interruption before version write | Pass | Clean rollback; verified backup retained; retry succeeded |
| 14 | Interruption after version write | Pass | Clean rollback; verified backup retained; retry succeeded |
| 15 | Rollback/restore/retry | Pass | Interrupted transaction rolled back; verified backup restored; retry at v2 |
| 16 | Restore from verified backup | Pass | Restored copy matches backup hash, size and v1 inventory |
| 17 | Stopped-host file copy | Pass | Main file + non-empty `-wal`, no `-shm`; v1 checks passed; copy migrated to v2 |
| 18 | v1 IPC compatibility | Pass | health/submit/get/cancel worked; newer `user_version` refused without modification |
| 19 | Journal-mode preservation | Pass | `DELETE` and `WAL` preserved across success, startup and interruption |
| 20 | Backup no-overwrite | Pass | Existing destination refused; first backup bytes/hash preserved; no partial file |
| 21 | Source preservation | Pass | SHA-256, size, mtime and v1 inventory unchanged; no migration records added |

The v1 IPC check also confirmed the health response advertises `protocolVersion=1` and the four v1
operations. The newer-version refusal exited with code `3` and a sanitized
`database_version_unsupported` message; the disposable database hash was unchanged.

### M.4 Original-database preservation

- Before and after (final run): length 77,824 bytes, SHA-256
  `7be6523d647b01efa7b8ed49a25f59344f4c51f372d96434a926643dc45330e9`, last write
  `2026-12-08T10:14:30.7256551Z`.
- Reopened read-only after the copy exercises: `user_version=1`, integrity `ok`, foreign-key
  violations `0`, `SchemaMigrations` absent, and every baseline count/state/key hash unchanged.
- No `Migration:AutoApply` was enabled against the source; the source was never a migration target.
- Deviation: the first read-only WAL open created `state.db-wal` (0 bytes) and `state.db-shm`
  (32,768 bytes) beside the source. The database file was not written and no committed data is in the
  WAL. These sidecars are retained, not deleted.

### M.5 Retained artifacts

- Acceptance root: `%LOCALAPPDATA%\RIO\acceptance` (owner-only ACL).
- Final results: `acceptance-results-20261213T041149117Z.json`.
- Final baseline: `baseline-20261213T041149117Z.json`.
- Final run directory: `run-20261213T041149117Z-*` (per-case disposable copies and backups).
- Earlier exploratory results, baselines, run directories and three additional verified backups are
  retained for audit. No database, backup or result artifact was deleted.

No original database write, migration, replacement or deletion occurred. This section does not
authorize a live migration.
