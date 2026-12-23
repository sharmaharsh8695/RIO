# RIO - Phase 4 M1b Stage 3 Implementation Report

Date: 2026-12-20
Milestone: Phase 4 M1b Stage 3 - runtime integration of terminal-task experience generation
Status: Stage 3 implemented and automated-tested. Experience IPC exposure, remaining M1b work and owner acceptance have not started; M1b is not marked complete.

## A. Summary

Stage 3 integrates the existing `Rio.Experience` contracts and `SqliteExperienceStore` into the `Rio.Runtime` task lifecycle without changing the immutable schema v2, adding packages, adding IPC operations or changing the protocol.

Implemented behavior:

- A content-free lifecycle journal port (`IExperienceLifecycleJournal`) and SQLite implementation reuse the existing `AuditEvents` table and its unique event key with `experience.creation_pending:<taskId>`. No schema or migration change was made.
- Terminal task experiences are created automatically for `succeeded`, `failed`, `canceled`, `interrupted` and `needs_review` states where the lifecycle can represent them. `needs_review` is recognized by the coordinator and reconciliation query but is not currently reachable through the public task repository lifecycle.
- Task identity, objective, session identity and timestamps come from the durable task row. `TaskDocument` now carries an optional `StartedUtc` read from the earliest `StateTransitions` transition to `running`; `SqliteTaskRepository` accepts an optional `IClock` used for submission, claim, cancellation, completion and recovery timestamps. Experience `CreatedUtc` comes from the store clock; `CompletedUtc` is the task terminal/update time; `LastVerifiedUtc` is set only for `Succeeded` and `Partial`.
- Outcome mapping is deterministic:
  - `Interrupted` task -> `interrupted`.
  - Agent report run state `Partial` -> `partial` with the last verified completed step when present.
  - Agent report run state `OutcomeUnknown` -> `failed`, with explicit uncertainty wording and no verified timestamp.
  - `Canceled` task or agent report `Canceled` -> `canceled`.
  - `Succeeded` task with no report or agent report `Succeeded` -> `succeeded`.
  - All other combinations (`Failed`, `Denied`, `Blocked`, `AwaitingApproval`, mismatched or invalid reports) -> `failed`.
- Agent report integration reads only structured, verified fields from a matching `agent_execution` report (`taskId`, `schemaVersion=1`, closed run state, safe step status counts, safe completed/failed/pending/awaiting-approval step IDs). Objectives, model output, raw error messages, report summaries, step descriptions and verification payloads are never copied into experience summaries or logs. A missing, malformed, foreign-task or non-agent result falls back to a valid task-level experience.
- Decisions remain empty because no verified decision source exists in the current task row or agent report; no decision text is invented. Partial experiences create open experience-owned follow-ups for unfinished steps using only validated structured agent-report step IDs and step statuses; the exact mapping is documented below. Pending, failed, verification-failed, skipped and awaiting-approval steps produce open follow-ups; completed/verified steps, denied/canceled steps and `OutcomeUnknown` steps do not. Follow-ups use `SourceKind=experience`, `SourceRef=<stepId>`, the configured experience scope, `State=open`, priority literal `unspecified` (the contract requires a non-empty value but no priority source exists), no due date, no decider and factual status text with no raw descriptions, errors, objectives or model prose.
- Idempotency is inherited from `SqliteExperienceStore` by `task_id`. Duplicate callbacks, crash/startup reconciliation retries and retries with different generated attempt IDs return the same experience and keep exactly one `experience.created:<taskId>` event. Identical objectives remain distinct task identities and independent experiences. Stage 2 identity-mismatch and deleted-experience behavior is preserved.
- Lifecycle wiring:
  - `RuntimeInitializationService` initializes the coordinator after database initialization and before `RecoverAfterUncleanShutdownAsync`, then runs reconciliation after recovery. Startup marks currently nonterminal tasks pending before recovery classifies them as interrupted, and retries terminal marked tasks that have no experience row.
  - `RuntimeRequestHandler.SubmitAsync` marks newly created queued tasks pending. `CancelAsync` marks cancellable tasks pending before requesting cancellation and records a queued task's immediate cancellation.
  - `TaskWorker` and `AgentTaskWorker` mark claimed tasks pending and record the terminal task immediately after `CompleteAsync` succeeds.
  - `ExperienceRuntimeCoordinator.RecordTerminalTaskAsync` catches experience persistence failures, logs only the task ID and exception type, leaves the task in its terminal state, and writes an idempotent fallback pending marker so startup reconciliation can retry. `ExperienceDeletedException` is logged as a warning and does not recreate the deleted identity.
- Runtime composition: `AddRioExperience(IConfiguration)` registers `ExperienceRuntimeOptions`, `IExperienceStore` -> `SqliteExperienceStore`, `IExperienceLifecycleJournal` -> `SqliteExperienceLifecycleJournal` and `ExperienceRuntimeCoordinator`. `Experience` remains disabled by default (`Experience:Enabled=false`). Enabling requires an explicit valid non-empty `Experience:ScopeId`; `appsettings.json` supplies the example value `local-user` alongside the disabled default. When disabled, the coordinator writes no scope, domain rows or experience audit markers and Phase 3 behavior is preserved.
- `Rio.Agent` remains free of `Rio.Experience`, `Rio.Persistence` and SQLite references; `Rio.Runtime` is the composition root and references `Rio.Experience` as permitted by the approved dependency direction.

### Follow-up correction for partial experiences (specification section 7.5)

The original Stage 3 implementation recorded outcome `partial` but left `FollowUps` empty, which missed the section 7.5 requirement that partial tasks record open follow-ups. The correction creates follow-ups atomically inside the existing `SqliteExperienceStore.RecordAsync` transaction, using only the existing `FollowUpDraft` contract and existing child-row persistence. No schema, migration, package, protocol or IPC change was made.

Exact mapping from validated structured execution state (`steps[].status` plus safe `steps[].stepId` in a matching `agent_execution` report, for an experience whose mapped outcome is `partial`):

| Structured step state | Follow-up created | Follow-up text template |
| --- | --- | --- |
| `Pending` | Yes, open | `Unfinished step is pending: <stepId>.` |
| `Failed` | Yes, open | `Unfinished step failed: <stepId>.` |
| `VerificationFailed` | Yes, open | `Unfinished step failed verification: <stepId>.` |
| `Skipped` | Yes, open | `Unfinished step was skipped: <stepId>.` |
| `AwaitingApproval` | Yes, open | `Unfinished step is awaiting approval: <stepId>.` |
| `Succeeded`, `Verified` | No | Completed/verified steps never produce follow-ups |
| `OutcomeUnknown` | No | Attempted uncertain work stays distinct: not completed, not pending/retryable and not converted into a follow-up |
| `Denied`, `Canceled`, `Running` | No | Denied/canceled states are not unfinished follow-up work; a running step in a terminal partial report is inconsistent |
| Missing, malformed, foreign or untrusted report; non-partial outcome; disabled mode | No | No follow-up is invented from prose, arrays alone, unrelated task reports or disabled recording |

Common follow-up fields: `SourceKind=Experience`, `SourceRef=<verified stepId>`, `ScopeId=<configured experience scope>`, `State=Open`, `Priority="unspecified"` (explicit no-priority sentinel; contract requires a non-empty opaque value), `DueUtc=null`, `DecidedBy=null`, and store-assigned `CreatedUtc`/`UpdatedUtc` equal to the creation time. Follow-up text is a deterministic factual status statement; step descriptions, capability/error codes, verification payloads, report summaries and arbitrary model prose are never copied. Only safe bounded `steps[].stepId` values matched with closed `steps[].status` enum values are eligible; malformed entries are ignored and conflicting duplicate step IDs are excluded entirely. The summary ID arrays are retained for execution/outcome summaries but are not used to create follow-ups.

Because follow-ups are part of the existing single creation transaction, retries or duplicate callbacks with different attempt IDs return the existing experience and its original follow-ups without duplicates, failed creation writes no partial rows, and experience deletion removes the owned follow-ups while preserving the existing tombstone/deletion behavior. Disabled mode writes none.

No artifacts, filesystem access, embeddings/retrieval, context assembly, automatic memory extraction, approvals, proactive behavior, auto-resumption, replay, new UI/voice/web surface or new packages were added.

## B. Files changed

Created in Stage 3:

- `src/Rio.Experience/IExperienceLifecycleJournal.cs` - content-free lifecycle marker port.
- `src/Rio.Persistence/SqliteExperienceLifecycleJournal.cs` - SQLite journal over existing `AuditEvents`; startup nonterminal marking and bounded unresolved-terminal query.
- `src/Rio.Runtime/ExperienceRuntime.cs` - `ExperienceRuntimeOptions`, outcome mapping, safe agent-report summary building, partial-experience follow-up derivation from validated step state, scope initialization, terminal recording, fallback marker and reconciliation coordinator.
- `src/Rio.Runtime/ExperienceServiceCollectionExtensions.cs` - composition-root registration for the experience store, lifecycle journal and coordinator.
- `tests/Rio.Runtime.IntegrationTests/ExperienceRuntimeIntegrationTests.cs` - 36 deterministic runtime integration tests using disposable SQLite databases, deterministic clocks/IDs and narrow test doubles (22 original Stage 3 tests plus 14 follow-up-correction regression cases).
- `docs/PHASE_4_M1B_STAGE_3_IMPLEMENTATION_REPORT.md` - this report.
- `docs/operations/PHASE_4_M1B_STAGE_3_RUNBOOK.md` - disposable-database verification and operational notes.

Modified in Stage 3:

- `src/Rio.Core/TaskRepository.cs` - optional `TaskDocument.StartedUtc`.
- `src/Rio.Persistence/SqliteTaskRepository.cs` - optional `IClock` (defaults to `SystemClock.Instance`), deterministic repository timestamps and earliest-running transition lookup for `StartedUtc`.
- `src/Rio.Runtime/Rio.Runtime.csproj` - project reference to `Rio.Experience`.
- `src/Rio.Runtime/Program.cs` - `AddRioExperience(builder.Configuration)` in the composition root.
- `src/Rio.Runtime/RuntimeServices.cs` - initialization ordering, submission/cancellation wiring, terminal worker recording.
- `src/Rio.Runtime/AgentRuntime.cs` - agent worker pending marker and terminal recording.
- `src/Rio.Runtime/appsettings.json` - example `Experience:ScopeId` while `Experience:Enabled` remains `false`.
- `docs/DEVELOPMENT_STATUS.md` - Stage 3 status, evidence and limitations.

Existing Stage 1-2 experience files were preserved. Existing user changes and untracked files were not reverted, staged, committed or cleaned.

## C. Features and requirements

| Requirement | Status |
| --- | --- |
| Automatic experience for succeeded, failed, canceled, interrupted and representable partial outcomes | Implemented and tested |
| Use existing `Rio.Experience` types/store and `SqliteExperienceStore`; no parallel model or persistence | Implemented and tested |
| Preserve objective/identity, sessions and accurate start/completion timestamps via existing clocks | Implemented and tested |
| Deterministic outcome mapping and verified-data summaries without raw transcripts/errors | Implemented and tested |
| Agent report integration preserving succeeded/failed/canceled/partial/outcome-unknown | Implemented and tested |
| Decisions/outcomes/follow-ups only from verified source data; no invented content | Implemented and tested: decisions intentionally empty; partial follow-ups created only from validated unfinished step state with factual status text and `unspecified` priority |
| Missing/malformed/foreign agent report still creates valid task-level experience | Implemented and tested |
| `task_id` idempotency, different attempt IDs, exactly one creation event, duplicate callbacks | Implemented and tested |
| Identical objectives remain separate tasks/experiences | Implemented and tested |
| Stage 2 mismatch and deleted-experience behavior preserved | Implemented and tested |
| Crash/retry paths avoid leaving terminal tasks without experience where safe retry is possible | Implemented and tested with documented best-effort marker limitation |
| Experience persistence failure never turns succeeded task into failed and is logged, not swallowed | Implemented and tested |
| Runtime composition root wiring and approved dependency direction | Implemented and tested |
| Disabled-by-default behavior writes no scope/domain/audit rows and preserves Phase 3 behavior | Implemented and tested |
| Pre-enabled terminal tasks not automatically backfilled | Implemented and tested; documented limitation |
| No schema, migration, package, protocol or IPC changes | Verified; none made |
| Improbable `needs_review` experience path | Implemented in coordinator/reconciliation; not reachable via current public repository lifecycle and not directly tested |

## D. Dependencies

No NuGet packages were added, removed, upgraded or downgraded. `Rio.Runtime.csproj` adds a project reference to the existing approved `Rio.Experience` project, consistent with Phase 4 specification section 4.2 (`Rio.Runtime` is the composition root). `dotnet restore Rio.sln` was run after the reference addition so project assets and transitive test compilation references were refreshed.

## E. Environment/system changes

None. No repository-external database, live RIO database, backup, registry, service, firewall, scheduled task, environment variable or system setting was modified. All tests used disposable SQLite databases under the OS temp directory.

## F. Tests

Commands were executed from `D:\RIO` against the final working tree.

1. Restore:
   - Command: `dotnet restore Rio.sln`
   - Result: succeeded; all projects were up to date for restore.
2. Full solution build:
   - Command: `dotnet build Rio.sln --no-restore`
   - Result: Build succeeded, 0 warnings, 0 errors.
3. Focused domain experience tests:
   - Command: `dotnet test tests\Rio.Experience.Tests\Rio.Experience.Tests.csproj --no-build -v minimal`
   - Result: 33 passed, 0 failed, 0 skipped.
4. Focused persistence experience tests:
   - Command: `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --filter "FullyQualifiedName~ExperienceStoreTests" -v minimal`
   - Result: 19 passed, 0 failed, 0 skipped.
5. Focused Stage 3 runtime integration tests:
   - Command: `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --filter "FullyQualifiedName~ExperienceRuntimeIntegrationTests" -v minimal`
   - Result: 36 passed, 0 failed, 0 skipped.
6. Full solution tests:
   - Command: `dotnet test Rio.sln --no-build -v minimal`
   - Result: 362 passed, 0 failed, 2 skipped.
   - Suites: Core 16 passed; Experience 33 passed; Agent 68 passed; Persistence 144 passed; Runtime integration 101 passed, 2 skipped.
   - Skipped: the pre-existing opt-in live-model placeholder (`AgentModelRuntimeIntegrationTests.LiveModelPlanningIsOptIn`) and the opt-in section 11.8 real-database acceptance harness (`RealPhase3DatabaseCopyAcceptanceTests.RealPhase3DatabaseCopyAcceptance`). Neither was enabled or run.
7. Diff whitespace check:
   - Command: `git diff --check`
   - Result: exit 0, no whitespace errors (only pre-existing CRLF line-ending advisories for already-present working-tree files).

Stage 3 coverage in `ExperienceRuntimeIntegrationTests` includes:

- All five reachable outcomes with accurate start/completion/creation/verification timestamps, summaries, scope, retention, policy metadata, null decision summaries, empty decisions and audit counts; the partial case with only a verified completed step creates no follow-up.
- Duplicate callbacks with different attempt IDs returning one experience, one creation event and distinct retry diagnostics without objective text.
- Identical objectives as distinct tasks, experiences and `FindSimilarAsync` candidates.
- Parameterized agent report translation for `Succeeded`, `Failed`, `Canceled`, `Partial` and `OutcomeUnknown`, including step status/ID summaries, last verified partial step, uncertainty wording and non-leakage of seeded raw report/error/description strings. The `Partial` case has mixed failed/pending/awaiting-approval steps and asserts exactly three open follow-ups on the verified experience and in SQLite, with no follow-up for the completed step.
- Partial pending, failed, awaiting-approval, verification-failed and skipped steps each create one open follow-up with `ExperienceId`, `SourceKind=Experience`, `SourceRef=<stepId>`, configured `ScopeId`, factual status text, `Priority=unspecified`, null due/decider and store-assigned timestamps; each is verified in SQLite and by store reload.
- Mixed completed/unfinished partial steps create follow-ups only for unfinished steps; verified/succeeded, denied, canceled and `OutcomeUnknown` steps never receive follow-ups. A partial report with only completed/verified steps creates none.
- `OutcomeUnknown` is preserved as failed/uncertain with null `LastVerifiedUtc`, no follow-ups, and an unverified step that is never described as completed; in a partial report an `OutcomeUnknown` step still gets no follow-up while a pending step does.
- Missing, malformed, malformed-step and foreign reports create no follow-ups; extra untrusted prose and summary-array-only data are not converted into follow-ups or copied into summaries.
- Duplicate callbacks and retries with different attempt IDs preserve one experience, the original follow-up rows/IDs/text and one `experience.created` event without duplicate follow-ups.
- Deleting a partial experience removes its owned follow-ups, records `followUpsDeleted` in the content-free deletion audit, scrubs the experience row and is not recreated by retry or reconciliation.
- Disabled mode creates no partial follow-ups, experiences, scopes or experience audit rows and leaves terminal task state unchanged.
- Decision/follow-up non-invention: no raw step description, error code, verification payload, report summary or objective appears in follow-up text or summaries.
- Worker-level provider failure creating a task-level failed experience without raw provider error text.
- Missing, plan-proposal, foreign-task, unsafe-error-code and malformed/foreign agent report cases producing valid task-level experiences with sanitized summaries.
- Experience store failure keeping the task succeeded with no task error, logging only task ID/exception type, retaining the pending marker and reconciling once after restart.
- Fallback pending marker when no prior marker exists and creation fails, followed by successful reconciliation.
- Queued cancellation through the request handler and running cancellation through the worker, including idempotent repeated cancellation.
- Deleted experience not recreated by direct retry or reconciliation, with scrubbed row and original creation/attempt audit unchanged.
- Stage 2 identity-mismatch audit preservation with unchanged original experience.
- Startup recovery marking a claimed running task interrupted, recording one interrupted experience with the original start time, and repeating initialization without duplication.
- Crash-after-terminal-transition reconciliation creating one experience from the pending marker and original task timestamps.
- Terminal task completed before enablement is not backfilled when enablement starts later.
- Disabled recording preserving existing success/cancellation behavior and writing no memory scope, TaskExperiences, decisions, follow-ups or `experience.*` audit rows.
- Composition-root registration/validation for enabled and disabled configuration, including rejection of enabled empty scope.
- Assembly dependency-direction assertions for `Rio.Agent`, `Rio.Experience` and `Rio.Runtime`.

## G. Errors and fixes

- The initial Stage 3 test compile failed with missing `Rio.Experience` types in `Rio.Runtime.IntegrationTests` because project assets were stale after adding the `Rio.Experience` project reference to `Rio.Runtime.csproj`; `dotnet restore Rio.sln` refreshed transitive references and the build then succeeded with 0 warnings/0 errors.
- The first fallback-marker test expected two store calls but constructed the restarted coordinator against the raw store rather than the recording wrapper; the test was corrected to reuse the wrapper after enabling it, and the focused run later passed (36/36 after the follow-up correction).
- The review-identified section 7.5 gap (partial experiences had empty follow-ups) was corrected in `ExperienceRuntime.cs` and covered by 14 additional regression test cases; the final focused run passed 36/36 and the full solution passed 362 tests with 2 skipped.
- No unresolved build or test errors remain.

## H. Deviations

- `IExperienceLifecycleJournal` and `SqliteExperienceLifecycleJournal` were added as a narrow internal port/adapter so pending markers can use existing `AuditEvents` without schema or migration changes. This adds no schema, package, protocol or IPC surface.
- The pending marker is written best-effort before task processing/terminal transition rather than atomically inside `CompleteAsync` (which lives in `Rio.Core` and must not depend on experience). If the pre-transition marker write fails and the process crashes after the terminal commit but before the experience attempt or its fallback marker, that task can remain without an experience; a later successful creation attempt or fallback marker preserves retryability. This is documented as a residual limitation.
- `ExperienceRuntimeOptions.ScopeId` has no code default; enabling requires an explicit valid configured value. `appsettings.json` supplies `local-user` as an example while keeping `Experience:Enabled=false`.
- Decisions are not populated because no verified decision source exists in the task row or agent report; no content is invented. Partial experiences create open follow-ups only from validated `steps[].stepId` and exact `steps[].status` values as defined in the mapping table above, with factual status text, `Priority="unspecified"` because the contract requires a non-empty value but no priority source exists, no deadline and no decider. The prior Stage 3 report statement that all experiences have empty follow-ups is superseded by this correction for partial experiences; follow-ups remain empty for non-partial experiences, missing/malformed/foreign reports, completed steps, `OutcomeUnknown`, denied/canceled states and disabled mode.
- `needs_review` is handled by the coordinator/reconciliation but is not added to `TaskStateMachine.IsTerminal` and has no current public transition path in Stage 3 scope.
- No commit or push was performed; the existing staged index was not modified.

## I. Security and privacy review

Checked:

- Experience objectives come only from the durable task input; objectives are not written to logs or audit details. Pending-marker audit details contain only `taskId`, `attemptId` and timestamp.
- Agent reports are treated as untrusted structured data: only exact `kind=agent_execution`, matching `taskId`, `schemaVersion=1`, closed enum values and safe bounded IDs/statuses contribute to summaries and partial follow-ups. Raw report summaries, step descriptions, verification payloads, error messages and model output are never copied into experience summaries, follow-up text, audit rows or logs.
- Partial follow-up text is generated only from a fixed status template and an already-validated safe `stepId`; `SourceRef` is the same bounded safe ID, `DueUtc`/`DecidedBy` are null, `Priority` is the explicit `unspecified` sentinel, and the shared experience policy still credential-screens text, priority, reference and decider before persistence. Malformed/untrusted/foreign reports and prose-only data yield no follow-ups; conflicting duplicate step IDs are excluded.
- Failure logs contain only task ID and exception type; deleted-experience warnings contain only task ID. The store failure test explicitly asserts seeded failure/objective text is absent from logs.
- Task error summaries include only a lowercase safe error code (bounded length and credential-screened); unsafe codes are omitted.
- Experience persistence failures do not change terminal task state and are logged at error level; they are not silently swallowed.
- Deleted experience identities are not recreated and reconciliation skips their scrubbed rows.
- Disabled mode performs no scope creation and writes no experience-domain or marker rows.
- Dependency direction is asserted by test: `Rio.Agent` references neither `Rio.Experience` nor `Rio.Persistence`/SQLite; `Rio.Experience` references neither persistence nor SQLite; `Rio.Runtime` references `Rio.Experience`.

Not checked:

- No live database, real backup or M0 fixture database was accessed.
- No experience IPC/CLI/UI surface exists in Stage 3, so no manual IPC checks were performed.
- No prolonged multi-process contention or process-crash-injection soak test beyond deterministic startup/reconciliation tests was performed.
- No credential-pattern detector review beyond the existing shared screening calls was changed or expanded.

## J. Manual black-box testing

None performed by the coding agent in Stage 3 beyond the automated disposable-database integration tests. Because Stage 3 adds no IPC operation, manual black-box interaction is limited to owner review of the automated test evidence and the disposable-database procedure in `docs/operations/PHASE_4_M1B_STAGE_3_RUNBOOK.md`. Do not point any manual check at the real RIO database or backups.

## K. Remaining work and risks

- Experience IPC exposure (list/get/search/correction/delete over the protocol), UI, and owner acceptance remain M1b work and are not implemented or claimed. M1b is not complete.
- Terminal tasks completed before `Experience:Enabled=true` are not automatically backfilled (Phase 4 specification section 7.5). This is intentional and tested.
- If the best-effort pre-transition pending marker fails and a crash occurs after the terminal transition before any experience attempt/fallback marker, that task may not be recovered automatically. Where the task later reaches a recording attempt, the fallback marker preserves retryability.
- Startup initialization requires the lifecycle marker scan to succeed; failure fails runtime startup rather than continuing without recoverable experience markers.
- Decisions remain unpopulated because no verified source exists in the current task/agent-report contract. Partial experiences create follow-ups only from validated structured step state for pending/failed/verification-failed/skipped/awaiting-approval steps; no follow-up is created for non-partial outcomes, completed/verified steps, `OutcomeUnknown`, denied/canceled steps, missing/malformed/foreign reports or disabled mode. The required non-empty priority field uses the explicit `unspecified` sentinel because no priority source exists; no due date, owner or recommendation is invented. There is no runtime/IPC/UI workflow yet to transition or act on these follow-ups (Stage 2 store operations exist; experience IPC exposure remains future M1b work).
- Reconciliation processes at most 1,000 unresolved task IDs per run; larger unresolved sets are handled over subsequent safe startups/runs.
- Heavy multi-process SQLite contention stress is not covered; existing SQLite timeout behavior applies.
- Residual risk remains around arbitrary secrets in user objectives, which are stored as the experience objective by design and bounded/screened by existing policy and credential detection.

## L. Final acceptance matrix

| Criterion | Result | Evidence |
| --- | --- | --- |
| Automatic experience creation for all reachable terminal outcomes | Pass | 36 focused runtime integration tests; full suite |
| Accurate task start/completion timestamps through `IClock` and task history | Pass | Deterministic mutable-clock assertions |
| Deterministic outcome mapping and sanitized verified-data summaries | Pass | Mapping theory and non-leakage assertions |
| Agent report translation: decisions remain empty; partial follow-ups only from verified unfinished step state; no invented content | Pass | Partial mapping theory, mixed/completed-only/outcome-unknown/malformed/foreign tests and SQLite child-row assertions |
| Partial pending, failed and awaiting-approval follow-ups plus mixed completed/unfinished and no follow-up for completed steps | Pass | Theory and mixed-step tests against disposable SQLite |
| Duplicate callbacks and retries with different attempt IDs do not duplicate partial follow-ups | Pass | Duplicate-callback and different-attempt-id tests plus Stage 2 idempotency tests |
| Partial experience deletion removes owned follow-ups; disabled mode creates none | Pass | Partial-deletion tombstone test and disabled-partial test |
| Missing/malformed/foreign reports fall back to task-level experience | Pass | Missing/Untrusted test |
| `task_id` idempotency, different attempt IDs, duplicate callbacks | Pass | Idempotency test and Stage 2 tests |
| Identical objectives remain separate and independently retrievable | Pass | Identical-objectives test |
| Stage 2 mismatch/deleted behavior preserved | Pass | Mismatch and deleted-experience tests |
| Store failure does not fail task, logs safely, remains retryable | Pass | Store-failure and fallback-marker tests |
| Crash/recovery paths: interrupted startup and crash-after-terminal reconcile | Pass | Recovery and reconciliation tests |
| Pre-enabled terminal tasks not backfilled | Pass | Pre-enablement test |
| Disabled feature preserves existing behavior and writes no rows | Pass | Disabled-mode test |
| Composition root and dependency direction | Pass | Composition and assembly-reference tests |
| Full solution restore/build/tests | Pass | Restore succeeded; build 0 warnings/0 errors; 362 passed, 0 failed, 2 skipped |
| No schema/migration/package/protocol/IPC changes | Pass | Diff review |
| Experience IPC / M1b owner acceptance / remaining M1b work | Not implemented | Outside Stage 3 scope; M1b not marked complete |
