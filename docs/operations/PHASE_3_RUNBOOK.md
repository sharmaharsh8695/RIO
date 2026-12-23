# Phase 3 Agent Orchestration — Build, Run and Manual Verification

Status: implementation verified by automated tests on 2026-12-11. The owner ran manual Tests A
and B on 2026-12-11 and both passed. The coding agent did not independently re-execute those
manual procedures; the recorded results are owner-reported evidence.

## 1. Build and automated tests

From `D:\RIO` with the .NET 10 SDK:

```powershell
dotnet restore Rio.sln
dotnet build Rio.sln --nologo
dotnet test Rio.sln --nologo --no-build
```

Observed on 2026-12-11:

- Build: `0 Warning(s)`, `0 Error(s)`.
- `Rio.Core.Tests`: 14 passed.
- `Rio.Persistence.Tests`: 9 passed.
- `Rio.Agent.Tests`: 68 passed.
- `Rio.Runtime.IntegrationTests`: 55 passed, 1 skipped.
- Total: 146 passed, 1 skipped, 0 failed. The skipped test is the opt-in Layer 2 live-model
  placeholder; live model capability measurement belongs to `tools/Rio.AgentEval`.

No new package was added. Existing pinned versions in `Directory.Packages.props` are unchanged.

## 2. Agent mode configuration

Agent mode is off by default. The worker choice is exclusive:

- `Agent:Enabled=false` → Phase 1 `TaskWorker` runs (default).
- `Agent:Enabled=true` → `AgentTaskWorker` runs; the Phase 1 worker is not registered.

Keys in `src/Rio.Runtime/appsettings.json`:

| Key | Default | Meaning |
|---|---:|---|
| `Agent:Enabled` | `false` | Enables the agent planner/executor worker |
| `Agent:AutoApproveReversibleLocal` | `true` | Pre-authorizes R1 reversible-local actions |
| `Agent:AllowPrivilegedDestructive` | `false` | Allows R3 actions to request approval; they are still denied unless an approval gate approves them |
| `Agent:MaxAttemptsPerStep` | `2` | Total attempts for retryable R0 failures |
| `Agent:StepTimeoutSeconds` | `10` | Per-step adapter timeout |
| `Agent:MaxSteps` | `8` | Plan step limit |
| `Agent:MaxDepth` | `5` | Dependency depth limit |

Keep `Ollama:Enabled=false` unless the owner authorizes a separate live smoke test. For a
process-local override without editing or setting machine-wide state:

```powershell
$env:Agent__Enabled = "true"
$env:Ollama__Enabled = "false"
```

Use a disposable database:

```powershell
$env:RIO_DATABASE_PATH = Join-Path $env:TEMP "rio-phase3-manual\state.db"
dotnet run --project src/Rio.Runtime
```

## 3. Manual test A — wiring without a live model (safe default)

Purpose: prove agent-mode composition and graceful provider failure without inference.

1. Start the host with `Agent:Enabled=true` and `Ollama:Enabled=false` as above.
2. In another terminal:

   ```powershell
   dotnet run --project tools/Rio.DevCli -- health
   dotnet run --project tools/Rio.DevCli -- submit "Write a short report into the sandbox."
   dotnet run --project tools/Rio.DevCli -- get <task-id>
   ```

3. Expected: health is `ok` with model provider `not_checked`; the submitted task reaches
   `failed` with a sanitized `provider_unavailable` error. No plan is executed and no
   capability adapter is called. This only verifies wiring and failure handling.

**Recorded result (owner, 2026-12-11): PASS.** Runtime startup and health succeeded, and the
task failed with the expected sanitized `provider_unavailable` error; no plan or capability ran.

## 4. Manual test B — opt-in live planning (requires owner authorization)

Do not run this until the owner authorizes a live-model stage and confirms the exact local
model artifact. Phase 2 evidence does not authorize production use.

1. Confirm local Ollama is running and the configured model exists. Use the same model
   reference configured in `Ollama:ModelReference` (provisional `qwen3.5:4b`).
2. Start the host with `Agent:Enabled=true` and `Ollama:Enabled=true`, using a disposable
   database.
3. Submit a benign request whose only available capability is the in-memory sandbox, for
   example: `Write the text "hello" to /sandbox/report.txt.`
4. Poll `get <task-id>`.

Possible truthful outcomes:

- `succeeded` with `result.kind = agent_execution` and a `workspace.write` step `Verified`.
  This proves the full live path for that response.
- `failed` with `model_output_invalid`, `unsupported_capability`, `invalid_arguments` or
  `provider_unavailable`. This is a model or provider limitation for that attempt; it does
  not indicate a deterministic runtime defect. The Phase 2 readiness score (about 62/100 for
  both evaluated models) makes invalid plans plausible.
- `failed` with `approval_required` if a response proposes an R1 action while
  `AutoApproveReversibleLocal` is false, or an R3 action. Phase 3 has no approval IPC/resume.
- `failed` with `outcome_unknown` if a side effect has an uncertain outcome. Do not retry a
  side-effecting task blindly.

5. Stop the host with Ctrl+C. Never delete the database while the host is running.

**Recorded result (owner, 2026-12-11): PASS.** Live Qwen3.5 4B planning and in-memory sandbox
execution succeeded with task ID `c86d2d854ee244cfb40b1d35d25abfdc`.

- Final task state: `succeeded`; run state: `Succeeded`.
- Steps: `workspace.write` — `Verified`, 1 attempt; `workspace.read` — `Succeeded`, 1 attempt.
- No failed, pending or approval-waiting steps.
- Approximate completion time: 19.2 seconds.
- Ollama settings in effect: `think=false`, `num_predict=1024`; planner deadlines unchanged.

This is one successful live path for the provisional model artifact, not a production model
approval or a reliability benchmark.

## 5. What is intentionally not available

- No approval or resume IPC operation. Approval-required work ends as a failed task with a
  structured report and must be redesigned in a later phase.
- No automatic resume after restart. Interrupted agent tasks remain nonterminal until Phase 1
  startup recovery classifies them as `interrupted`; their checkpoint keeps the agent
  snapshot for inspection, but the worker does not claim them again.
- No dynamic replanning; the model does not see step outputs or revise the plan.
- No production file, shell, browser, email or messaging capability. `notifications.draft`
  only returns a local draft with `sent=false`.
- No real approval channel, so `AllowPrivilegedDestructive=true` alone is insufficient to
  execute a destructive action.

## 6. Troubleshooting

- `provider_unavailable`: Ollama is disabled, not running, or the configured model is absent.
  This is expected in manual test A.
- `provider_timeout`: structured planning requests set `think=false` and cap generation at
  1,024 tokens; the 30-second per-attempt and 60-second overall deadlines remain unchanged.
  If timeouts persist, inspect model load time, prompt size and local hardware rather than
  raising the timeout budget blindly.
- `model_output_invalid` / `unsupported_capability` / `invalid_arguments`: the model did not
  satisfy the `action_plan` contract after one correction attempt. Inspect the task error and,
  if needed, the audit events; raw model content is not logged.
- `approval_required`: policy requires approval and no approval channel is configured.
- `outcome_unknown`: a side-effecting step was interrupted, timed out, or its adapter threw
  after a possible side effect. A verification that was interrupted after a successful adapter
  call also produces this state (`verification_interrupted`). Reconcile manually; do not
  assume the action did or did not occur, and never retry a side-effecting task blindly.
- A user cancellation during side-effecting execution is reported as `failed` with
  `outcome_unknown`, not as a plain `canceled` task. This is intentional: cancellation cannot
  prove that the action did not happen.
- A canceled read-only step, or a cancellation before adapter invocation, is reported as
  `canceled` and its durable attempt record is closed as `canceled`. It is not left as an
  unresolved `intent`; reconciling the checkpoint should show no step with a dangling intent.
- Startup refuses the database: inspect ACL/version errors; do not delete or downgrade an
  unknown database.

## 7. Security notes for manual testing

- Use only the loopback Ollama endpoint; no external provider is configured.
- Do not submit secrets. Phase 1 screening is pattern-based and not a general secret scanner.
- Logs contain event/error types and IDs, not goals, plan arguments, draft bodies or model
  content. Audit records store capability/step IDs and argument hashes, not raw arguments.
- The sandbox is in-memory only. It does not read or write the real filesystem.
- Agent mode is opt-in and must not be configured as a machine-wide or startup default
  without owner approval.
