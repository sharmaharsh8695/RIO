# Phase 3 Implementation Report

Date: 2026-12-09; finalized 2026-12-11.
Status: Phase 3 orchestration foundation complete; automated verification passing; owner manual
Tests A and B passed on 2026-12-11. Documented limitations remain. No commit or push was made.

## A. Summary

Phase 3 adds RIO's first real agent orchestration path. A natural-language goal from the
existing durable queue is converted into one strictly validated `action_plan`, executed by a
deterministic runtime with policy and approval boundaries, bounded retries/timeouts,
post-action verification, cancellation and interruption handling, durable step progress, and
a structured `agent_execution` report. The model proposes; the runtime authorizes and
executes.

New modules are `src/Rio.Agent` (provider-neutral orchestration), `src/Rio.Capabilities.Sandbox`
(reviewed in-memory capability pack), a SQLite-backed execution store, an opt-in
`AgentTaskWorker`, and four test layers. Phase 1 behavior remains the default; agent mode is
off unless `Agent:Enabled=true`. No production model was selected. The implementation work did
not run a live model; the owner's later manual Test B is recorded in sections J and P.

## B. Files changed

### Created

| File | Purpose |
|---|---|
| `src/Rio.Agent/Rio.Agent.csproj` | Provider-neutral orchestration library; references Contracts only. |
| `src/Rio.Agent/RiskClass.cs` | R0–R3 risk enum owned by application code. |
| `src/Rio.Agent/Capabilities.cs` | Descriptor/argument/registry/adapter/verifier contracts and registries. |
| `src/Rio.Agent/AgentPlan.cs` | Plan, step, limits and validation-result records. |
| `src/Rio.Agent/AgentPlanHashing.cs` | Stable canonical plan/step SHA-256 hashes for identity and approval binding. |
| `src/Rio.Agent/CapabilityArgumentValidator.cs` | Strict scalar argument validation with no free-form schema. |
| `src/Rio.Agent/AgentPlanValidator.cs` | Strict plan schema, capability, dependency, cycle, size and depth validation. |
| `src/Rio.Agent/AgentPlanScheduler.cs` | Deterministic topological ordering. |
| `src/Rio.Agent/AgentPlanner.cs` | Provider-neutral planner with bounded prompt, one repair attempt and deadlines. |
| `src/Rio.Agent/AgentExecution.cs` | Run/step/attempt states, snapshot, structured report and execution options. |
| `src/Rio.Agent/AgentPorts.cs` | Clock, durable store, policy, approval ports and default no-approval gate. |
| `src/Rio.Agent/AgentPolicy.cs` | Deterministic R0–R3 policy. |
| `src/Rio.Agent/AgentOrchestrator.cs` | Intent-before-effect execution, retries/timeouts, verification, resume, reporting. |
| `src/Rio.Capabilities.Sandbox/Rio.Capabilities.Sandbox.csproj` | Sandbox capability pack project. |
| `src/Rio.Capabilities.Sandbox/SandboxWorkspace.cs` | In-memory `/sandbox` with path confinement. |
| `src/Rio.Capabilities.Sandbox/SandboxCapabilities.cs` | Five capabilities, adapters and verifiers; draft never sends. |
| `src/Rio.Persistence/SqliteAgentExecutionStore.cs` | Agent snapshot/step/audit persistence in schema v1 tables. |
| `src/Rio.Runtime/AgentRuntime.cs` | Opt-in `AgentTaskWorker` and cancellation watcher. |
| `src/Rio.Runtime/AgentServiceCollectionExtensions.cs` | Testable agent composition root; registers clock and all agent services. |
| `tests/Rio.Agent.Tests/Rio.Agent.Tests.csproj` | Layer 1/4 test project. |
| `tests/Rio.Agent.Tests/TestSupport.cs` | Predefined provider, stub adapters/verifiers/approval, in-memory store and plan builders. |
| `tests/Rio.Agent.Tests/PlanValidationTests.cs` | Strict validation, limits, cycles, duplicates and invalid Unicode. |
| `tests/Rio.Agent.Tests/PlannerTests.cs` | Predefined-response planning, repair attempt, provider errors, empty output. |
| `tests/Rio.Agent.Tests/ExecutionTests.cs` | Policy, approval, retry, timeout, verification, cancellation, resume/no-replay, reporting. |
| `tests/Rio.Agent.Tests/PersistenceTests.cs` | SQLite snapshot/step durability and failed-result persistence. |
| `tests/Rio.Agent.Tests/EndToEndTests.cs` | Layer 4 goal → plan → verified side effect → durable result; approval resume. |
| `tests/Rio.Agent.Tests/SandboxTests.cs` | Path confinement, reversible operations and draft-only notification. |
| `tests/Rio.Runtime.IntegrationTests/AgentModelRuntimeIntegrationTests.cs` | Layer 3 real Ollama HTTP adapter + fake transport + worker lifecycle. |
| `tests/Rio.Runtime.IntegrationTests/AgentCompositionTests.cs` | DI resolution and safe defaults. |
| `docs/architecture/PHASE_3_SPECIFICATION.md` | Implemented contract, policy, execution, persistence and boundaries. |
| `docs/operations/PHASE_3_RUNBOOK.md` | Build/test, configuration and manual verification procedures. |
| `docs/PHASE_3_IMPLEMENTATION_REPORT.md` | This report. |

### Modified

| File | Purpose |
|---|---|
| `src/Rio.Persistence/Rio.Persistence.csproj` | Reference `Rio.Agent` for the execution store. |
| `src/Rio.Persistence/SqliteTaskRepository.cs` | Persist structured reports for failed tasks; preserve agent snapshot through completion/interruption checkpoints. |
| `src/Rio.Runtime/Rio.Runtime.csproj` | Reference `Rio.Agent` and `Rio.Capabilities.Sandbox`; copy `appsettings.json`. |
| `src/Rio.Runtime/Program.cs` | Delegate agent registration to `AddRioAgent`; choose agent or Phase 1 worker. |
| `src/Rio.Runtime/appsettings.json` | Add safe-default `Agent` section; keep Ollama disabled. |
| `Rio.sln` | Add the two new source projects and `Rio.Agent.Tests`. |
| `docs/ARCHITECTURE.md` | Link the Phase 3 specification. |
| `docs/DECISIONS.md` | Add D-018 Phase 3 implementation decision. |
| `docs/DEVELOPMENT_STATUS.md` | Record Phase 3 status, evidence and limitations. |

No existing evaluation artifact under `tools/Rio.AgentEval/` or `tools/Rio.ModelEval/` was
modified. No Phase 1 test file was modified.

## C. Features and requirements

| Requirement | Status | Evidence |
|---|---|---|
| Goal → structured plan acceptance | Implemented and tested | `PlannerTests`, `AgentModelRuntimeIntegrationTests`, `EndToEndTests` |
| Strict plan validation: fields, operation IDs, argument schemas, dependencies, duplicates, cycles, max size/depth | Implemented and tested | `AgentPlanValidator`, `PlanValidationTests` |
| Contradictory instructions | Partially implemented | Structural contradictions (unknown/duplicate fields, identical steps, duplicate IDs, self/missing deps, cycles, extra `approved` fields) are rejected. Semantic contradictions between prose fields are not machine-detectable and are not claimed. |
| Runtime-owned capability registry | Implemented and tested | `Capabilities.cs`, sandbox pack, composition test |
| Permission enforcement and approval boundary | Implemented and tested | `AgentPolicy`, `AgentOrchestrator`, `ExecutionTests`; no approval channel exists |
| Execution state transitions | Implemented and tested | `AgentRunState`/`AgentStepStatus`, orchestrator tests |
| Tool result handling | Implemented | Status/error/retry classification; adapter output is not fed back to the model in Phase 3 |
| Post-action verification | Implemented and tested for sandbox write/delete | Verifiers; verified in Layer 4 and verification-failure tests |
| Error classification and bounded recovery | Implemented and tested | Retry/timeout/outcome-unknown/verification tests |
| Durable task/step progress | Implemented and tested | `SqliteAgentExecutionStore`, `PersistenceTests`, checkpoint preservation |
| Structured completed/failed/pending report | Implemented and tested | `AgentExecutionReport`; persisted for succeeded, failed and canceled agent runs |
| Four test layers separated | Implemented, Layer 2 opt-in not run | 146 passed, 1 skipped; Layer 2 uses `tools/Rio.AgentEval` |
| Qwen tests not prerequisites for deterministic correctness | Pass | Deterministic suite is green without a live model |
| No arbitrary shell / unrestricted filesystem / real email / external commitments | Pass | No such capability is registered; sandbox is in-memory; draft never sends |
| No destructive action without explicit authorization | Pass | R3 denied by default; even with `AllowPrivilegedDestructive=true`, no approval channel exists |
| Model replaceability, no model-specific core logic | Pass | Planner depends on `IModelProvider` + model reference; no vendor branching |
| Qwen provisional / Granite alternative | Pass | Configuration only; no production selection |
| Preserve Phase 1 behavior and tests | Pass | Phase 1 tests unchanged and green; default worker unchanged |

## D. Dependencies

None added, removed or upgraded. No installation command was run. Existing centrally pinned
packages only (`Microsoft.Data.Sqlite`, `Microsoft.Extensions.Hosting`,
`Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio`).

## E. Environment/system changes

None. No environment variable, PATH, service, driver, registry, firewall, startup,
scheduled-task, security setting or system-wide configuration was changed. Tests use
process-local temporary directories. No model was downloaded, moved or deleted.

## F. Tests

Commands executed from `D:\RIO`:

```powershell
dotnet build Rio.sln --nologo
dotnet test Rio.sln --nologo --no-build
git diff --check
```

Results on 2026-12-11:

- Build: succeeded, `0 Warning(s)`, `0 Error(s)`.
- `Rio.Core.Tests`: 14 passed, 0 failed, 0 skipped.
- `Rio.Persistence.Tests`: 9 passed, 0 failed, 0 skipped.
- `Rio.Agent.Tests`: 68 passed, 0 failed, 0 skipped.
- `Rio.Runtime.IntegrationTests`: 55 passed, 0 failed, 1 skipped.
- Total: **146 passed, 0 failed, 1 skipped**.
- The skipped test is `AgentModelRuntimeIntegrationTests.LiveModelPlanningIsOptIn`, a static
  Layer 2 placeholder. Live capability evidence is produced by `tools/Rio.AgentEval`.
- `git diff --check`: exit code 0 (only pre-existing Git LF→CRLF notices for already
  modified files).

Layer mapping:

- **Layer 1 deterministic runtime:** plan validation, planner with predefined responses,
  policy/approval, retries/timeouts, verification, cancellation, resume/no-replay,
  persistence, sandbox confinement and DI composition.
- **Layer 2 model capability:** opt-in/not run in this suite; existing Phase 2.3 evaluation is
  the evidence. Both models scored about 62/100 and are not production-approved.
- **Layer 3 model-runtime integration:** real `OllamaModelProvider` HTTP parsing with a fake
  transport, prompt/registry contents, strict validation, execution and worker lifecycle.
  Worker mapping is covered for `Succeeded`, `Denied`, `AwaitingApproval`, `OutcomeUnknown`
  and provider failure, including durable state after an adapter exception and host shutdown.
- **Layer 4 end-to-end:** goal → predefined model plan → real SQLite/sandbox → verified side
  effect → durable task result; approval interruption and fresh-instance resume.

## G. Errors and fixes

1. **Missing DI clock.** The first composition test showed `IAgentClock` was not registered,
   which would have failed at runtime when agent mode was enabled. Fixed by registering
   `SystemAgentClock` in `AgentServiceCollectionExtensions`; a DI validation test now covers
   it.
2. **SQLite foreign-key failure in E2E tests.** Agent execution for synthetic task IDs had no
   `Tasks` row. Fixed by creating and claiming a real submission in those tests; not a product
   defect (agent runs must belong to a durable task).
3. **Checkpoint overwrite lost the agent snapshot.** Phase 1 `CompleteAsync` replaced the
   checkpoint with a phase-only object. Fixed by merging the existing `agent` snapshot into
   completion and interruption checkpoints while retaining `phase` and `automaticResume`.
4. **Sandbox trailing slash.** `/sandbox/` was rejected. Normalization now accepts one
   trailing slash and maps it to `/sandbox`; traversal cases remain rejected.
5. **Report state casing in a test.** The structured report uses PascalCase enum names. The
   test expectation was corrected; no product change.
6. **Untrusted correction channel.** The planner repair message could contain model-proposed
   identifiers. It is now marked `untrusted` rather than `trusted`.
7. **Empty provider content.** A successful provider result with empty content could throw.
   It is now classified as `invalid_json` and remains repairable within the one retry.

## H. Deviations

- Approval and resume IPC were not implemented; this phase has no approval channel, so
  approval-required work ends as a failed task. Documented and covered by tests.
- No dedicated agent table or schema version bump; the existing `Checkpoints`, `TaskSteps`
  and `AuditEvents` tables are reused as planned.
- Failed tasks now persist `result_json` (Phase 1 only persisted success results). This is a
  deliberate, compatible extension required for structured failure reports. Agent
  `agent_execution` reports are also preserved for canceled runs so completed steps and
  uncertain outcomes are not erased; non-agent cancellation results remain discarded.
- Completion/interruption checkpoints now retain the `agent` snapshot in addition to the
  existing `phase`/`automaticResume` fields.
- Layer 2 is represented by the existing opt-in `tools/Rio.AgentEval` evidence plus a skipped
  placeholder; no live model run was performed in this implementation.
- Dynamic replanning and model-visible tool outputs are not implemented.

## I. Security and privacy review

Checked:

- No shell, real filesystem, browser, email, messaging or external network capability is
  registered. `workspace.*` is in-memory and confined to `/sandbox`; traversal, `..`/`.`
  segments, backslashes and drive letters are rejected. `notifications.draft` returns
  `sent=false`.
- Policy is deterministic and model-independent. R3 is denied by default; R2 requires
  approval. A model cannot self-authorize through extra JSON fields; unknown fields such as
  `approved` are rejected.
- Intents are persisted before side effects; uncertain side effects become
  `outcome_unknown` and are not replayed.
- Audit events store task/step IDs and argument hashes, not raw arguments or content.
- The durable checkpoint stores the bounded plan (including plan arguments) as task state in
  the ACL-protected local database; it is not written to logs or audit events.
- Worker logs record error types only; goals, plan content, draft bodies and model output are
  not logged.
- The user goal and planner correction message are marked `untrusted` in provider messages.
- Approval requests bind task/step/capability/argument hash/risk, but no approval channel is
  configured.

Not checked / residual risk:

- Live model behavior and prompt-injection resistance were not measured in this phase.
- Phase 1 limitations remain: cross-account pipe denial untested, credential screening is
  pattern-based and incomplete, side effects may be ambiguous after a crash.
- A same-user process is not isolated from the runtime by the named pipe.

## J. Manual black-box testing

Manual black-box testing was performed by the owner on 2026-12-11. The coding agent did not
independently re-execute these tests; the results below are owner-reported evidence. The
procedures are in `docs/operations/PHASE_3_RUNBOOK.md`.

- **Manual Test A (safe, no model): PASS.** Runtime startup and health succeeded, and the
  submitted agent task reached the expected `failed/provider_unavailable` result with no
  plan execution or capability call.
- **Manual Test B (opt-in live planning): PASS.** The owner enabled Ollama with the provisional
  Qwen3.5 4B model, and live planning plus in-memory sandbox execution succeeded.
  - Task ID: `c86d2d854ee244cfb40b1d35d25abfdc`
  - Final task state: `succeeded`; run state: `Succeeded`
  - Completed plan steps: `workspace.write` — `Verified`, 1 attempt; `workspace.read` —
    `Succeeded`, 1 attempt
  - No failed, pending or approval-waiting steps
  - Approximate completion time: 19.2 seconds
  - Ollama settings in effect: `think=false`, `num_predict=1024`; planner deadlines unchanged

Automated worker and end-to-end paths remain separately covered without the full host process.
The manual run proves one successful live path for this model artifact; it is not a production
model approval or a reliability benchmark.

## K. Remaining work and risks

- Approval/resume IPC and UI are required before approval-blocked work can continue.
- No dynamic replanning; the model cannot inspect step outputs or revise a plan.
- No production file, shell, browser, messaging or email adapters.
- Live model reliability is supported by one successful owner smoke test only; Phase 2.3
  evidence remains diagnostic and below a production threshold.
- Agent state is inspectable through the checkpoint and `TaskSteps` but has no dedicated
  query operation; a later phase may add a table/API.
- Automatic resume after restart is intentionally absent; interrupted work is not replayed.
- Full-host manual coverage is limited to Tests A and B. Failure paths such as approval blocks
  and `outcome_unknown` were exercised by automated tests, not manually induced.
- Sandbox-only execution, no real Windows capabilities, no proactive engine, no approval/resume
  interface and no production-approved model remain open limitations, not Phase 3 defects.

## L. Final acceptance matrix

| Acceptance criterion | Result | Evidence |
|---|---|---|
| Goal → plan → controlled execution | PASS | Layer 3/4 tests, orchestrator |
| Strict plan contract and limits | PASS | `PlanValidationTests` |
| Unknown/unsupported capability rejection | PASS | planner and validator tests |
| Duplicate IDs, identical steps, missing deps, cycles, depth | PASS | `PlanValidationTests` |
| Model cannot self-authorize | PASS | extra-field rejection tests |
| Deterministic policy and approval boundary | PASS | `ExecutionTests`, policy tests |
| R3 denied by default | PASS | `PrivilegedActionIsDeniedByDefaultEvenWithApproval` |
| Bounded retry; side effects not blindly retried | PASS | retry/timeout tests |
| Post-action verification | PASS | write/delete verifier tests; verification failure test |
| Cancellation | PASS | cancellation test; worker watcher |
| Interruption/resume without replaying side effects | PASS | interrupted side-effect/read-only tests; Layer 4 resume |
| Durable task/step progress | PASS | SQLite persistence tests; checkpoint preservation |
| Structured completed/failed/pending report | PASS | report tests; failed-result persistence |
| Four test layers kept distinct | PASS (Layer 2 not run) | traits and project split; 146 passed, 1 skipped |
| Model-vs-runtime defects classified separately | PASS | Layer 1 no live model; Layer 2 opt-in; Layer 3 fake transport; semantics documented |
| Phase 1 tests preserved | PASS | all Phase 1 tests unchanged and green |
| No unapproved dependencies/system changes | PASS | none added or changed |
| No arbitrary shell / unrestricted filesystem / email | PASS | capability registry contains none |
| Model replaceability / no model-specific core logic | PASS | `IAgentPlanner`/`IModelProvider` boundary |
| Approval/resume workflow | NOT IMPLEMENTED (declared) | No IPC operation; task fails with `approval_required` |
| Live model manual verification | PASS (owner-run, 2026-12-11) | Manual Test B task `c86d2d854ee244cfb40b1d35d25abfdc`; `succeeded`, two verified/completed steps, ~19.2 s |
| Production model selection | NOT DONE (out of scope) | Candidate remains provisional; one smoke test is not production approval |
| Phase 3 foundation completion | PASS, subject to documented limitations | Build/tests green; Tests A and B passed; limitations retained in this report |

## M. Correction addendum — execution exceptions and cancellation (2026-12-11)

This addendum records the post-review correction. It does not change the architecture,
Phase 1 behavior, default configuration, capability set or model choice.

### Root causes

1. **Adapter exceptions escaped the orchestrator.** The adapter call only caught
   `OperationCanceledException`. Any other exception propagated after the durable attempt was
   still `Intent` and the step was `Running`. The worker then caught the exception and wrote a
   generic `internal_error` with no report, hiding whether a side effect had occurred.
2. **Cancellation erased uncertainty.** Cancellation during a side-effecting adapter call was
   recorded as `Canceled` regardless of whether the adapter had started. A cancellation during
   verification rethrew, so the worker completed the task as `Canceled`. `CompleteAsync` also
   forced `Canceled` and dropped the result whenever cancellation had been requested, which
   could erase a completed/verified report.

### Changes

- `src/Rio.Agent/AgentOrchestrator.cs`
  - Catches ordinary adapter exceptions without exposing exception text. Side-effecting steps
    append an `OutcomeUnknown` attempt and persist `OutcomeUnknown` step and run state; they are
    never retried. Non-side-effecting steps use the existing bounded retry, then fail as
    `Failed` (`adapter_exception`) instead of remaining `Running`.
  - Adds `HandleCancellationAsync`: cancellation before invocation is `Canceled`; cancellation
    after a side-effecting invocation begins is `OutcomeUnknown` (`canceled_side_effect`) with
    a terminal attempt record and no replay.
  - Verification cancellation after a successful adapter call persists `OutcomeUnknown`
    (`verification_interrupted`) and returns the structured report.
  - Durable snapshot/audit writes use a non-canceled token when the caller token is already
    canceled, so shutdown cannot discard terminal state.
  - Read-only timeouts/uncertainties are retried within the bound and end as `Failed`, never
    `Running`.
- `src/Rio.Runtime/AgentRuntime.cs`
  - A `Canceled` agent run now passes its structured report to `CompleteAsync`; it is no longer
    replaced by a null result.
- `src/Rio.Persistence/SqliteTaskRepository.cs`
  - `CompleteAsync` recognizes `agent_execution` reports and preserves them across
    cancellation, including `Failed`/`OutcomeUnknown` reports. Non-agent cancellation behavior
    is unchanged, preserving Phase 1 semantics.
- Added regression tests in `tests/Rio.Agent.Tests/ExecutionTests.cs`,
  `tests/Rio.Agent.Tests/TestSupport.cs` and
  `tests/Rio.Runtime.IntegrationTests/AgentModelRuntimeIntegrationTests.cs`.
- Updated `docs/architecture/PHASE_3_SPECIFICATION.md`,
  `docs/operations/PHASE_3_RUNBOOK.md`, `docs/DEVELOPMENT_STATUS.md` and this report.

### Classification rules

| Situation | Run/step outcome | Retry? |
|---|---|---|
| Exception from a side-effecting adapter | `OutcomeUnknown`, attempt `OutcomeUnknown` | Never |
| Exception from a non-side-effecting adapter, attempts remain | `Pending` then retry | Bounded by `MaxAttemptsPerStep` |
| Exception from a non-side-effecting adapter, bound exhausted | `Failed` (`adapter_exception`) | No |
| Cancellation before adapter invocation | `Canceled` | No |
| Cancellation during a side-effecting invocation | `OutcomeUnknown` (`canceled_side_effect`) | Never |
| Adapter succeeds, verification interrupted | `OutcomeUnknown` (`verification_interrupted`) | No |
| Adapter succeeds and verifies | `Succeeded`/`Verified` | No |

### Regression tests added

- `SideEffectingAdapterExceptionBecomesOutcomeUnknownWithoutRetry` (Layer 1)
- `ReadOnlyAdapterExceptionIsRetriedWithinBound` (Layer 1)
- `ReadOnlyAdapterExceptionExhaustsRetriesAsFailureNotRunning` (Layer 1)
- `VerificationCancellationAfterAdapterSuccessPreservesUncertainty` (Layer 1)
- `UserCancellationDuringSideEffectIsOutcomeUnknownNotCanceled` (Layer 1)
- `AgentWorkerPersistsAnOutcomeUnknownReportFromTheOrchestrator` (Layer 3)
- `AgentWorkerPersistsOutcomeUnknownWhenTheAdapterThrows` (Layer 3)
- `AgentWorkerDoesNotReportASideEffectAsSimplyCanceled` (Layer 3)
- `AgentWorkerPreservesDurableUncertainStateOnHostShutdown` (Layer 3)

All tests assert persisted SQLite state and/or the observable `TaskDocument` result, not only
in-memory return values.

### Verification

Complete suite rerun on 2026-12-11 from `D:\RIO`:

- `dotnet build Rio.sln --nologo`: succeeded, 0 warnings, 0 errors.
- `Rio.Core.Tests`: 14 passed.
- `Rio.Persistence.Tests`: 9 passed.
- `Rio.Agent.Tests`: 68 passed.
- `Rio.Runtime.IntegrationTests`: 55 passed, 1 skipped.
- Total: **146 passed, 0 failed, 1 skipped**.
- `git diff --check`: exit code 0.

No live model was run, no real external side effect was introduced, no dependency or system
setting changed, and no commit or push was made. Remaining limitations are unchanged: no
approval/resume IPC, no automatic resume, and an `OutcomeUnknown` side effect still requires
manual reconciliation and must not be blindly retried.

## N. Correction addendum — canceled attempt records (2026-12-11)

Independent review found that two cancellation paths set the step and run to `Canceled` but
left the durable `AgentAttemptRecord` at `Intent`:

1. Cancellation after the intent was persisted but before the adapter was invoked.
2. Cancellation during a non-side-effecting adapter invocation.

A step could therefore be terminal while its latest attempt still looked unresolved.

### Changes

- `src/Rio.Agent/AgentExecution.cs`: added a terminal `Canceled` value to
  `AgentAttemptStatus`, appended after the existing values so stored names and numeric values
  are unchanged. The checkpoint uses camel-case string enum serialization, so the new value is
  written as `"canceled"` and existing checkpoints still deserialize.
- `src/Rio.Agent/AgentOrchestrator.cs`:
  - Cancellation before adapter invocation appends a `Canceled` attempt (`canceled`) before
    persisting the `Canceled` step and run.
  - Cancellation during a non-side-effecting adapter invocation does the same in
    `HandleCancellationAsync`.
  - The side-effecting cancellation path keeps its existing `OutcomeUnknown`
    (`canceled_side_effect`) attempt and is still never retried.
  - A shared `AppendAttempt` helper keeps the terminal record shape consistent; historical
    `Intent` records remain alongside the terminal record, matching the existing
    `Completed`/`Failed` pattern.
- No schema change, enum renumbering, capability or architecture change.

### Regression tests added

- `CancellationAfterIntentPersistClosesTheAttemptAndDoesNotInvokeTheAdapter` (Layer 1) drives
  cancellation after the `agent.step.intent` audit, asserts the adapter was never called, and
  verifies the latest attempt contains a terminal `Canceled` record rather than only `Intent`.
- `CancellationDuringReadOnlyAdapterClosesTheAttemptAsCanceled` (Layer 1) cancels inside a
  read-only adapter, asserts `Canceled` task state, and verifies the latest attempt is resolved.
- `CanceledAttemptStatusSurvivesCheckpointRoundTrip` (Layer 1 persistence) saves and reloads a
  canceled snapshot through SQLite, asserts the `Canceled` attempt, step and run survive, and
  asserts the checkpoint stores the new attempt status as the string `"canceled"`.

### Verification

Complete suite rerun on 2026-12-11 from `D:\RIO`:

- `dotnet build Rio.sln --nologo`: succeeded, 0 warnings, 0 errors.
- `Rio.Core.Tests`: 14 passed.
- `Rio.Persistence.Tests`: 9 passed.
- `Rio.Agent.Tests`: 68 passed.
- `Rio.Runtime.IntegrationTests`: 55 passed, 1 skipped.
- Total: **146 passed, 0 failed, 1 skipped**.
- `git diff --check`: exit code 0.

No live model, external side effect, dependency, system setting, commit or push was involved.

## O. Correction addendum — Ollama planning timeout (2026-12-11)

Independent investigation found that structured planning could spend its 30-second attempt on
the model's thinking trace. A direct Ollama probe with thinking disabled, `num_ctx=4096`,
`num_predict=256` and `temperature=0` returned valid JSON in 9.78 seconds with empty thinking
output. The interactive mode of the same model showed lengthy thinking.

### Changes

- `src/Rio.Providers.Ollama/OllamaModelProvider.cs`
  - Adds top-level `think=false` to every `/api/generate` request, so structured RIO calls do
    not request or wait for a thinking trace.
  - Keeps `temperature=0` and `num_ctx` from the existing validated `OllamaOptions`.
  - Reduces `num_predict` from 2,048 to the named constant `PlanningOutputTokens=1,024`.
  - Keeps the provider's request deadline enforcement unchanged; the planner's 30-second
    per-attempt and 60-second overall deadlines are unchanged.
- `tests/Rio.Runtime.IntegrationTests/OllamaProviderTests.cs`
  - Captures outgoing request bodies and asserts `think=false`, `format="json"`, `stream=true`,
    `num_ctx=4096`, `temperature=0`, and `num_predict=1024`.
  - Adds a timeout/caller-cancellation regression proving the structured request still returns
    `provider_timeout` for an expired deadline and propagates caller cancellation as
    `OperationCanceledException`.

### `num_predict` rationale

A valid action plan is one compact JSON object with at most 8 steps. Typical plans are well
under 1,024 tokens; 1,024 tokens is roughly 4 KiB of JSON, about half of the planner's
existing 8,192-byte output bound. This preserves headroom for valid multi-step plans while
halving the previous cap and preventing runaway verbose generation. The 8,192-byte output
limit and one bounded repair attempt remain in place, so an over-limit plan is still rejected
safely rather than silently accepted.

The 30-second per-attempt and 60-second overall deadlines are intentionally unchanged. The
correction addresses wasted generation rather than loosening the timeout budget.

### Verification

Complete suite rerun on 2026-12-11 from `D:\RIO` after stopping an unrelated pre-existing
`Rio.Runtime` host that was occupying the named pipe:

- `dotnet build Rio.sln --nologo`: succeeded, 0 warnings, 0 errors.
- `Rio.Core.Tests`: 14 passed.
- `Rio.Persistence.Tests`: 9 passed.
- `Rio.Agent.Tests`: 68 passed.
- `Rio.Runtime.IntegrationTests`: 55 passed, 1 skipped.
- Total: **146 passed, 0 failed, 1 skipped**.
- `git diff --check`: exit code 0.

No live model was run, no model selection, capability, dependency or system setting changed,
and no commit or push was made.

## P. Finalization — owner manual acceptance (2026-12-11)

Documentation-only finalization after the owner ran the manual procedures. The coding agent
did not re-execute Tests A or B; the evidence below is owner-reported.

- **Manual Test A (wiring without a live model): PASS.** Runtime startup and health succeeded,
  and the submitted task failed with the expected sanitized `provider_unavailable` error.
- **Manual Test B (live planning plus sandbox execution): PASS.**
  - Task ID: `c86d2d854ee244cfb40b1d35d25abfdc`
  - Final task state: `succeeded`; run state: `Succeeded`
  - Steps: `workspace.write` — `Verified`, 1 attempt; `workspace.read` — `Succeeded`,
    1 attempt
  - No failed, pending or approval-waiting steps
  - Approximate completion time: 19.2 seconds
  - Ollama settings in effect: `think=false`, `num_predict=1024`; planner deadlines unchanged
- Automated suite at finalization: 146 passed, 0 failed, 1 skipped; build 0 warnings,
  0 errors (reported evidence, not re-run during this documentation-only task).

Phase 3 orchestration foundation is marked complete subject to the limitations in sections I
and K. No production model, real Windows capability, proactive engine, memory/continuity
implementation or approval/resume interface is claimed. Phase 4 prerequisites are recorded in
`docs/ROADMAP.md` and as a proposed decision in `docs/DECISIONS.md`.

## Manual verification commands

```powershell
cd D:\RIO
dotnet build Rio.sln --nologo
dotnet test Rio.sln --nologo --no-build
```

For agent-mode manual checks, follow `docs/operations/PHASE_3_RUNBOOK.md`.
