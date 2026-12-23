# RIO - Phase 4 M1b Stage 3 Runtime Experience Integration Runbook

Status: Stage 3 implemented and automated-tested 2026-12-20 (including the partial-experience follow-up correction for specification section 7.5). Applies to immutable schema v2 only. Related documents: `docs/architecture/PHASE_4_SPECIFICATION.md` (sections 4.3-4.4, 7, 16.2, 17), `docs/PHASE_4_M1B_STAGE_3_IMPLEMENTATION_REPORT.md`, `docs/PHASE_4_M1B_STAGE_2_IMPLEMENTATION_REPORT.md`, `docs/DEVELOPMENT_STATUS.md`.

## 1. Scope

Stage 3 wires terminal-task experience creation into `Rio.Runtime`:

- Automatic idempotent experience recording for terminal tasks when `Experience:Enabled=true`.
- Content-free pending markers in existing `AuditEvents` (`experience.creation_pending:<taskId>`) written best-effort before processing/terminal transition and scanned at startup.
- Startup order: database initialization, ensure configured experience scope, mark nonterminal tasks pending, classify prior incomplete tasks, reconcile marked terminal tasks that lack an experience row.
- Request-handler and worker integration for submission, cancellation and terminal completion.
- Safe task-level fallback summaries and strict structured-field extraction from `agent_execution` reports.
- Partial experiences create open experience-owned follow-ups for unfinished steps from validated structured step status/ID data only, using existing `FollowUps` persistence (no invented descriptions, deadlines, owners or priorities).
- Failure isolation: experience persistence errors are logged without task content and never turn a succeeded task into a failed task; creation including any partial follow-ups is one transaction.
- Feature remains disabled by default with no scope, domain-row or experience-marker writes when disabled.

Not in Stage 3: experience IPC/CLI operations, experience correction/version UI, artifact operations, automatic memory extraction, embeddings/retrieval, context assembly, approvals, proactive events, auto-resumption/replay, schema v2 changes/migrations or M2+ work. Stage 3 completes only the runtime generation portion, not M1b as a whole.

## 2. Safety rules

- Never point tests, verification or this runbook at the owner's real RIO database or backups (`%LOCALAPPDATA%\RIO\...`). Use disposable SQLite databases under the OS temp directory only.
- Do not create, modify or migrate schema v2 in any manual check. Stage 3 requires the existing immutable v2 schema; no migration is added.
- Do not enable `Experience:Enabled=true` against the live database as a verification shortcut.
- Do not treat this runbook as permission to access the live database or to implement/run Stage 4+ or IPC work.
- Do not weaken report validation, safe-ID filtering, credential screening, scope checks or content-free logging/audit rules.
- Dispose of temporary databases only after each check is complete.

## 3. Configuration

Default (`src/Rio.Runtime/appsettings.json`):

```json
"Experience": {
  "Enabled": false,
  "ScopeId": "local-user"
}
```

- `Experience:Enabled` defaults to `false`; disabled mode preserves Phase 3 behavior and writes no `MemoryScopes` row, `TaskExperiences` row, experience child row or `experience.*` audit row.
- When enabled, `Experience:ScopeId` must be a valid non-empty scope. The application does not invent a default scope. The sample value `local-user` is only an example supplied in configuration.
- On enabled startup, the configured user scope is ensured through `IMemoryStore.EnsureScopeAsync` before task recovery and experience recording. This does not enable or perform automatic memory extraction.
- Enabling affects tasks that reach terminal states/startup recovery after enablement. Tasks already terminal before enablement are not backfilled (specification section 7.5).

## 4. Verification procedure (disposable data only)

Commands from `D:\RIO`:

1. Restore solution (needed after project-reference changes):

   `dotnet restore Rio.sln`

2. Full solution build:

   `dotnet build Rio.sln --no-restore -v minimal`

   Expected: build succeeded, 0 warnings, 0 errors.

3. Focused domain experience tests:

   `dotnet test tests\Rio.Experience.Tests\Rio.Experience.Tests.csproj --no-build -v minimal`

   Expected on 2026-12-20: 33 passed, 0 failed, 0 skipped.

4. Focused persistence experience tests (Stage 2 regression check):

   `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --filter "FullyQualifiedName~ExperienceStoreTests" -v minimal`

   Expected on 2026-12-20: 19 passed, 0 failed, 0 skipped.

5. Focused Stage 3 runtime integration tests:

   `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~ExperienceRuntimeIntegrationTests" -v minimal`

   Expected on 2026-12-20: 36 passed, 0 failed, 0 skipped.

6. Full solution tests:

   `dotnet test Rio.sln --no-build -v minimal`

   Expected on 2026-12-20: 362 passed, 0 failed, 2 skipped. Suites: Core 16 passed; Experience 33 passed; Agent 68 passed; Persistence 144 passed; Runtime integration 101 passed, 2 skipped. Skips are the pre-existing opt-in live-model placeholder and the opt-in section 11.8 real-database acceptance harness; neither is run by this procedure.

7. Whitespace check:

   `git diff --check`

   Expected: exit 0, no whitespace errors in modified/new files (pre-existing CRLF warnings may appear).

All Stage 3 tests create disposable v2 databases under the temp directory and remove them on disposal. No manual database creation is required for the automated checks.

## 5. Operational behavior

### Startup order

1. `SqliteDatabase.InitializeAsync` performs normal schema validation/creation behavior. No schema change is added by Stage 3.
2. When experience recording is enabled, `ExperienceRuntimeCoordinator.InitializeAsync` validates the configured scope, ensures the user scope exists, and marks all currently nonterminal tasks (`queued`, `running`, `cancel_requested`, `awaiting_approval`) with the idempotent marker `experience.creation_pending:<taskId>`.
3. `RecoverAfterUncleanShutdownAsync` classifies prior incomplete tasks as `interrupted` without automatic resume.
4. `ReconcileAsync` lists marked terminal tasks (`succeeded`, `failed`, `canceled`, `interrupted`, `needs_review`) that have no `TaskExperiences` row and attempts idempotent creation for each (bounded to 1,000 candidates per run).

### Task lifecycle integration

- `submit-text` marks the newly created queued task pending after durable creation.
- `cancel-task` marks a cancellable task pending before requesting cancellation; a queued task canceled immediately is recorded immediately.
- `TaskWorker` and `AgentTaskWorker` mark the claimed task pending before processing and record the final task state immediately after `CompleteAsync` succeeds.
- A repeated callback, duplicate cancellation or startup retry returns the existing experience by `task_id` and does not add another `TaskExperiences` row or `experience.created` event.

### Outcome and summary mapping

| Task/report state | Experience outcome | Notes |
| --- | --- | --- |
| Task `interrupted` | `interrupted` | No automatic resume; start time from earliest `running` transition |
| Agent report `Partial` | `partial` | Last verified completed step named when present; open follow-ups for unfinished steps per mapping below |
| Agent report `OutcomeUnknown` | `failed` | Explicit uncertainty summary; `LastVerifiedUtc` null |
| Task `canceled` or agent report `Canceled` | `canceled` | Completed steps retained in summary if reported |
| Task `succeeded` with no report or report `Succeeded` | `succeeded` | `LastVerifiedUtc` set to terminal task time |
| Task `failed` or any other/denied/blocked/awaiting/mismatched state | `failed` | Task-level safe summary; no raw error payloads |

### Partial follow-up mapping (specification section 7.5)

Follow-ups are created only when the mapped outcome is `partial` and only from a validated matching `agent_execution` report (`kind`, `taskId`, `schemaVersion=1`, closed status enums, safe bounded `stepId`). They are written in the same `RecordAsync` transaction as the experience.

| Validated `steps[].status` | Follow-up | Text template |
| --- | --- | --- |
| `Pending` | Open follow-up | `Unfinished step is pending: <stepId>.` |
| `Failed` | Open follow-up | `Unfinished step failed: <stepId>.` |
| `VerificationFailed` | Open follow-up | `Unfinished step failed verification: <stepId>.` |
| `Skipped` | Open follow-up | `Unfinished step was skipped: <stepId>.` |
| `AwaitingApproval` | Open follow-up | `Unfinished step is awaiting approval: <stepId>.` |
| `Succeeded`, `Verified` | None | Completed/verified steps never get follow-ups |
| `OutcomeUnknown` | None | Uncertain attempted work remains distinct and is not represented as pending/retryable or completed |
| `Denied`, `Canceled`, `Running` | None | Not treated as unfinished follow-up work |
| Missing/malformed/foreign/untrusted report, non-partial outcome, disabled mode | None | No prose- or array-derived follow-up is invented |

Common fields for each created row: `experienceId` set by the store to the owning experience, `sourceKind=experience`, `sourceRef=<stepId>`, `scopeId=<configured Experience:ScopeId>`, `state=open`, `priority=unspecified` (explicit sentinel because the contract requires non-empty priority but no priority source exists), `dueUtc=null`, `decidedBy=null`, and creation/update timestamps equal to the experience creation time. Only safe step IDs and fixed status templates enter follow-up text; step descriptions, error codes, verification payloads, report summaries and model prose never do. Malformed step entries are ignored and conflicting duplicate step IDs are excluded. The report's status/ID arrays remain summary inputs only, not follow-up sources.

Summaries use only structured, verified fields: task outcome/state, safe error code, report run state, safe step IDs and status counts. Agent report parsing requires exact `kind=agent_execution`, matching `taskId`, `schemaVersion=1` and closed enum values; otherwise the experience uses task-level summaries and creates no follow-ups. Raw report summaries, step descriptions, verification payloads, error messages, objectives and transcripts are never copied into summaries, follow-up text, logs or audit rows. Decisions remain empty because no verified decision source exists in the current contracts.

### Failure handling and retry

- Experience creation runs after the terminal task state is committed. A store or journal failure does not change task state and is logged with task ID and exception type only.
- On failure, the coordinator attempts an idempotent fallback pending marker. The terminal task remains retryable at the next startup reconciliation. Experience, partial follow-ups (if any), links and the creation audit event are written in one transaction, so a failed creation leaves no partial follow-up rows.
- Duplicate callbacks and retries with different attempt IDs return the existing experience and its original follow-up rows/IDs without adding duplicates; a later retry does not overwrite the original follow-ups.
- `ExperienceDeletedException` is logged as a warning and the deleted identity is not recreated. Deleted experiences retain their scrubbed `status='deleted'` row, so reconciliation does not select them. Deleting a partial experience removes its experience-owned follow-ups and records the count in the content-free deletion audit.
- If the pre-transition pending marker failed and the process crashed after the terminal commit before any creation attempt or fallback marker, automatic recovery cannot prove the task was expected to have an experience; this residual limitation is documented in the implementation report.
- A journal read failure at startup is logged and reconciliation records zero tasks rather than crashing; a journal write failure during enabled initialization fails runtime startup safely instead of running without recoverable markers.

## 6. Troubleshooting

| Symptom | Cause | Action |
| --- | --- | --- |
| Runtime startup fails with `ExperienceValidationException` | `Experience:Enabled=true` with missing/invalid `Experience:ScopeId` | Configure a valid explicit scope or leave experience disabled |
| Task terminal but no experience row | Experience disabled at the time, store failure awaiting reconciliation, or residual marker-write/crash gap | Check `Experience:Enabled`; inspect structured logs for task ID/exception type; restart against the same disposable/operational database to run reconciliation; do not log objectives or raw errors |
| Experience pending marker count grows for a deleted task | Task row deleted without experience creation | Reconciliation joins `Tasks` and ignores absent tasks; marker contains no content |
| `ExperienceDeletedException` in logs | Task identity belonged to a deleted experience | Expected warning; do not recreate; use a distinct task or approved correction process |
| `experience.created` missing after repeated callbacks | Creation never committed (store/journal failure) | Inspect `AuditEvents` for `experience.creation_pending:<taskId>` and logs; retry through safe startup reconciliation after fixing the environment |
| Unexpected decisions/follow-ups | Decisions must always be absent in Stage 3. Follow-ups are expected only for `partial` experiences from validated `Pending`, `Failed`, `VerificationFailed`, `Skipped` or `AwaitingApproval` step entries; none should exist for completed/verified, `OutcomeUnknown`, denied/canceled steps, non-partial outcomes, invalid/foreign reports or disabled mode | Treat any other decision/follow-up or any follow-up text containing raw descriptions/errors/prose as a defect; inspect `FollowUps` fields (`scope_id`, `source_ref`, `text`, `priority=unspecified`, `state=open`, null due/decider) on a disposable copy only |

## 7. Remaining limitations

- No experience IPC/CLI/UI surface exists; owner black-box checks are limited to automated test review and disposable-database verification.
- Tasks already terminal before enablement are not backfilled.
- The pending marker is written outside the task completion transaction; a crash in the narrow window after marker-write failure and before creation/fallback marker can leave that task without an experience.
- Decisions are not generated because no verified decision source exists. Partial experiences do generate open follow-ups from validated unfinished agent-report step state only (mapping above), with factual status text and the `unspecified` priority sentinel; no deadline, owner or recommendation is invented, and no follow-up is created for non-partial outcomes, completed/verified steps, `OutcomeUnknown`, denied/canceled steps, missing/malformed/foreign reports or disabled mode.
- No runtime/IPC/UI workflow exists yet to view, accept, dismiss or complete these follow-ups; Stage 2 `AddFollowUpAsync` and experience retrieval exist, while experience IPC exposure remains separate M1b work.
- `needs_review` is handled in coordinator/reconciliation code but no public runtime transition currently reaches it in Stage 3.
- Reconciliation is bounded to 1,000 marked tasks per run.
- Heavy multi-process SQLite contention is not stress-tested; existing database timeout behavior applies.
- M1b is not complete until experience IPC exposure, integration checks and owner acceptance are separately approved and completed.
