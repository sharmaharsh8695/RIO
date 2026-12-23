# RIO Phase 4 M0 — Migration, Backup and Restore Runbook

Status: M0 implementation, automated tests and the §11.8 real-copy acceptance are complete. No live
database migration is authorized or has been performed. This runbook does not authorize migrating
`%LOCALAPPDATA%\RIO\state.db` or any other existing user database. The §11.8 acceptance used
disposable copies only; a live migration remains a separate owner-approved procedure.

## 1. Defaults

| Setting | Default | Meaning |
|---|---|---|
| `Migration:AutoApply` | `false` | A populated older database is refused, not migrated. |
| `Backup:Directory` | `%LOCALAPPDATA%\RIO\backups` | Parent directory for verified pre-migration backups. |
| `Backup:RetainUntilOwnerAccepts` | `true` | Backups are retained; RIO never deletes them automatically. |
| `RIO_DATABASE_PATH` | `%LOCALAPPDATA%\RIO\state.db` | Existing runtime override. |

`Backup:Directory` may be overridden for a disposable/test database. Environment variables in the
configured value are expanded by the runtime composition root. The directory and database must pass
the existing per-user ACL checks; RIO does not repair ACLs.

## 2. Startup behavior

1. Empty database: schema v2 is created directly; no backup is produced and `SchemaMigrations` stays
   empty because no migration occurred.
2. Current version (v2): startup proceeds.
3. Older populated version (v1) with `Migration:AutoApply=false`: startup is refused with the
   sanitized code `migration_required`; the database is not modified and no backup is created.
4. Older populated version with `Migration:AutoApply=true`: a verified online backup is created,
   v1 → v2 is applied in one transaction, and the result is verified before commit.
5. Newer version: `database_version_unsupported`; the database is not modified.
6. Unversioned non-empty database: `database_unversioned`; the database is not modified.
7. Corrupt or unreadable database: a sanitized storage error; the file is not repaired or replaced.
8. Busy database: a sanitized failure after a bounded lock wait; the transaction is rolled back.

The runtime prints only a sanitized category and returns exit code `3` for migration/version
refusal. It never prints the database path, task text, prompts, checkpoint content or audit details.

Journal mode is preserved for existing databases. A v1 or v2 database keeps its recorded mode
(`DELETE`, `WAL` or otherwise) across ordinary startup, a successful migration, rollback and
interruption; RIO never switches an existing database to WAL. Only a brand-new empty database is
initialized in WAL mode, matching the pre-M0 runtime behavior. Verify the source mode with
`PRAGMA journal_mode;` before and after any approved migration exercise.

## 3. Backup artifacts

- Method: SQLite online backup API (`Microsoft.Data.Sqlite`), not an independent copy of the live
  database and sidecars.
- Name: `state-v<sourceVersion>-<UTC timestamp>.db`, for example
  `state-v1-20261212T103000123Z.db`. On a filename collision within the same millisecond, the runner
  appends `-1`, `-2`, and so on; an existing backup is never overwritten.
- Destination safety: the backup is written to an exclusively created sibling file named
  `<destination>.partial-<guid>`, hashed, then placed with an atomic no-overwrite move. A pre-existing
  destination is refused and its bytes are preserved. A failed backup deletes its partial artifact;
  `.partial-` names can never be mistaken for a valid backup. Two concurrent attempts at the same
  destination yield one winner and one safe refusal.
- Verification: the backup is reopened read-write and checked for `PRAGMA integrity_check = ok`,
  `PRAGMA user_version`, every Phase 1 table row count, task-state distribution, checkpoint JSON
  parseability, `PRAGMA foreign_key_check` cleanliness and key-column hashes.
- SHM independence: the `-shm` file is not a backup artifact and is never required. Do not copy a
  live database and its `-wal`/`-shm` sidecars and claim a consistent backup.
- Retention: RIO never deletes backups. Keep the pre-migration backup until at least one successful
  post-migration start and explicit owner acceptance. Manual archival/deletion is an owner action.
- Logs may record versions, counts, duration, size, hash and a path category; never database content.

## 4. Manual verification commands

Run these against a backup or a disposable copy, never against the live user database. Use
`Microsoft.Data.Sqlite` tooling or any SQLite client that supports `PRAGMA` statements.

```sql
PRAGMA integrity_check;          -- expect: ok
PRAGMA user_version;             -- expect: source version (v1 for a pre-migration backup)
SELECT COUNT(*) FROM Sessions;
SELECT COUNT(*) FROM Tasks;
SELECT COUNT(*) FROM Messages;
SELECT COUNT(*) FROM TaskSteps;
SELECT COUNT(*) FROM Checkpoints;
SELECT COUNT(*) FROM StateTransitions;
SELECT COUNT(*) FROM AuditEvents;
SELECT state, COUNT(*) FROM Tasks GROUP BY state ORDER BY state;
PRAGMA foreign_key_check;        -- expect: no rows
```

Do not paste counts or state names into bug reports if they could identify personal activity;
counts alone are normally safe, but content, filenames, paths and objectives must not be recorded.

## 5. Manual restore (owner action only)

Use only when the host is stopped and the owner has decided a restore is necessary. This restores a
verified backup; it does not migrate anything.

1. Stop the RIO host fully and confirm no process holds the database open.
2. Preserve the current database (do not delete it): copy `state.db`, and any `-wal` file, to a
   separate archive location for diagnosis.
3. Verify the chosen backup with the checks in section 4. Do not restore a backup that fails any
   check.
4. Copy the verified backup file over `state.db`. Do not copy a backup `-shm` file; remove any stale
   `state.db-shm` left by the stopped host.
5. If a stale `state.db-wal` remains from the old database, it must not be combined with the restored
   file. Archive it with the old database, or remove it only after the owner has confirmed the
   archive copy exists.
6. Restart the runtime. If the restored file is v1 and `Migration:AutoApply=false`, startup will
   refuse with `migration_required`; that is expected. Re-enabling automatic migration requires the
   separately approved procedure, not a manual override in normal operation.
7. Confirm startup health and the expected schema version. Record the restore in the owner's notes.

This runbook does not authorize destructive commands. Any deletion is a manual owner decision.

## 6. Stopped-host file-copy fallback

The SQLite online backup API remains the only **accepted primary** backup method. On 2026-12-13 the
fallback was independently exercised on a disposable copy: the main file plus a non-empty `-wal` were
copied, `-shm` was omitted, and the copy passed the same integrity, version, count, state, checkpoint
and foreign-key checks before migrating to v2. It is not promoted by that exercise and must not be
treated as equivalent to the online backup API without separate approval.

## 7. §11.8 acceptance

The §11.8 procedure was executed on 2026-12-13 against a verified online backup of the owner's real
Phase 3 database. All 21 recorded checks passed, including the five interruption points, rollback,
restore, repeated invocation, v1 IPC compatibility, journal-mode preservation, backup no-overwrite
and the stopped-host file copy. The original database file remained byte-identical and was never
migrated. Evidence is in `docs/PHASE_4_M0_IMPLEMENTATION_REPORT.md` §M and under
`%LOCALAPPDATA%\RIO\acceptance` (owner-only ACL).

The harness is opt-in and is skipped in the normal suite. To rerun it, set
`RIO_ACCEPTANCE_SOURCE` to the read-only source database and `RIO_ACCEPTANCE_DIR` to an owner-only
acceptance directory, then run the filtered integration test. It never opens the source for writing
and migrates only disposable copies. The first read-only WAL open may create a 0-byte `-wal` and a
`-shm` beside the source; the database file itself is unchanged.

A live migration of the owner's database remains a separate, explicitly approved procedure. This
acceptance does not authorize it.
