# RIO — Phase 3 Agent Orchestration Specification (Implemented)

Status: orchestration foundation complete; automated tests passing and owner manual Tests A and B
passed on 2026-12-11, subject to the documented limitations.
Last updated: 2026-12-11.

This specification records the Phase 3 implementation actually present in the repository. It
does not authorize production autonomy, live external actions, or a production model choice.
The model remains replaceable and is never the authorization authority.

## 1. Scope

Phase 3 adds the first genuine agent orchestration path:

1. Accept a natural-language goal from the existing durable task queue.
2. Ask the configured provider for one bounded, structured action plan.
3. Validate that plan strictly against an application-owned capability registry.
4. Execute the plan one step at a time through deterministic runtime code.
5. Enforce risk policy, approval boundaries, retries, timeouts, post-action verification,
   cancellation, interruption recovery and durable progress.
6. Persist a structured report of completed, failed, pending and approval-blocked steps.

Phase 3 does not add: an approval IPC operation or resume endpoint, dynamic replanning or
model-visible tool outputs, a production filesystem/messaging adapter, arbitrary shell
execution, real email sending, external commitments, destructive actions, memory retrieval,
proactive event processing, or UI/voice clients.

## 2. Projects and responsibilities

| Project | Responsibility |
|---|---|
| `src/Rio.Agent` | Provider-neutral plan contract, strict validator, scheduler, planner, policy, approval ports, execution state, orchestrator and ports. No SQLite, HTTP or sandbox dependency. |
| `src/Rio.Capabilities.Sandbox` | Reviewed in-memory capability pack and verifiers used to prove the execution pipeline. Not a production file/message integration. |
| `src/Rio.Persistence` | `SqliteAgentExecutionStore` using the existing schema v1 tables; no schema bump. |
| `src/Rio.Runtime` | Opt-in `AgentTaskWorker` and `AgentServiceCollectionExtensions` composition root. |
| `tests/Rio.Agent.Tests` | Layer 1 deterministic runtime and Layer 4 end-to-end tests. |
| `tests/Rio.Runtime.IntegrationTests` | Layer 3 model-runtime integration with the real Ollama HTTP adapter and a fake transport, plus composition and worker lifecycle tests. |

`Rio.Core` and the Phase 1 `ReasoningService` are unchanged. The agent contract is a new
`action_plan` JSON kind, separate from the Phase 1 informational `plan_proposal`. The
Phase 1 worker remains the default; agent mode is opt-in.

## 3. Action-plan contract

The model must return exactly one JSON object with these fields and no others:

```json
{
  "schemaVersion": 1,
  "kind": "action_plan",
  "summary": "short plan summary",
  "steps": [
    {
      "stepId": "s1",
      "capabilityId": "workspace.write",
      "arguments": { "path": "/sandbox/report.txt", "content": "..." },
      "description": "Write the report",
      "dependsOn": [],
      "expectedOutcome": "The file exists with the requested content"
    }
  ]
}
```

Strict validation rejects:

- Invalid JSON, a non-object root, wrong `schemaVersion`, or a kind other than `action_plan`.
- Missing required plan or step fields, duplicate JSON fields, or unknown fields.
- A plan larger than 8,192 bytes, more than 8 steps, or dependency depth greater than 5.
- Text fields longer than 1,024 characters; argument objects larger than 2,048 bytes.
- Step IDs that do not match `^[A-Za-z0-9][A-Za-z0-9_-]{0,63}$`, or duplicate step IDs.
- Identical steps (same capability and canonicalized arguments) in one plan.
- Missing dependencies, self-dependencies, duplicate dependencies, more than 8 dependencies,
  or dependency cycles.
- Unregistered capability IDs, unknown argument fields, missing required arguments, wrong
  scalar types, length/pattern violations, or an attempt to pass fields such as `approved`.
- Invalid Unicode instead of throwing.

Deterministic limits are configured in `AgentPlanLimits`; the worker/report path uses the
same limits for planning and execution. Semantic contradictions beyond these structural
checks (for example a step whose description disagrees with its expected outcome) are not
machine-detectable and are not claimed to be detected.

## 4. Planning

`ModelAgentPlanner` is provider-neutral:

- Goal input: non-empty valid text, at most 16,384 UTF-8 bytes.
- Request: system message containing the schema and registered capabilities; the user goal is
  marked `untrusted`. The correction message is also marked `untrusted` because its text can
  contain model-proposed identifiers.
- Attempts: at most two per task. A failed provider call is not retried. After one invalid
  plan, the planner adds the prior response and a correction instruction, then validates the
  next response with the same strict contract.
- Deadlines and sizes: at most 30 seconds per attempt, 60 seconds per planning task, 8,192
  output bytes, and 32,768 request bytes.
- Ollama structured generation explicitly sets `think=false`, `temperature=0`, and
  `num_predict=1024`, with `num_ctx` from `Ollama:MaxContextTokens`. The 1,024-token cap is
  roughly 4 KiB of JSON, about half the 8,192-byte outer bound; typical 8-step plans fit while
  runaway thinking or verbose output is bounded. The 30-second and 60-second deadlines are
  unchanged.
- No model statement can mark an action approved or skip validation.

## 5. Capability pack (Phase 3 sandbox)

All paths are confined to the in-memory `/sandbox` scope. Paths containing `..`, `.`
segments, backslashes, drive letters, or any prefix other than `/sandbox` are rejected. A
single trailing slash is normalized to the same scope. Nothing outside this in-memory object
is read or written.

| Capability | Risk | Side effect | Verification | Arguments |
|---|---|---|---|---|
| `workspace.list` | R0 read-only | No | Not required | `path` |
| `workspace.read` | R0 read-only | No | Not required | `path` |
| `workspace.write` | R1 reversible local | Yes | Required: re-read and compare content | `path`, `content` (≤4,096) |
| `workspace.delete` | R3 privileged/destructive | Yes | Required: confirm absence | `path` |
| `notifications.draft` | R1 reversible local | No | Not required | `recipient`, `body`; returns `sent=false` and never sends |

The seed file `/sandbox/notes.txt` exists only in memory. The sandbox pack is a test/proof
capability set, not a production integration.

## 6. Policy and approval

Policy is deterministic and application-owned:

| Risk class | Default decision |
|---|---|
| R0 read-only | Allow |
| R1 reversible local | Allow only when `Agent:AutoApproveReversibleLocal=true` (default); otherwise require approval |
| R2 consequential external | Require approval (no capability is registered in Phase 3) |
| R3 privileged/destructive | Deny unless `Agent:AllowPrivilegedDestructive=true`, then require approval |

There is no approval IPC channel in Phase 3. The default `NoApprovalGate` returns
`NotProvided`, so an approval-required step stops as `AwaitingApproval` and the task worker
records the task as `Failed` with `approval_required` and the structured report. Approvals
are not durable and expire at restart. A denied approval produces `Denied`; a policy denial
never calls the approval gate or the adapter. Approval requests bind task, step, capability,
argument hash and risk, but no approval UI or resume operation exists yet.

## 7. Execution pipeline

For a validated plan, `AgentOrchestrator`:

1. Validates the plan again and computes a stable plan hash.
2. Loads durable state. A different plan for an existing task is rejected (`plan_mismatch`).
3. Executes steps in deterministic topological order, preferring the original declaration
   order among ready steps.
4. Skips a step as `dependency_failed` if any dependency failed, was denied, unknown or was
   skipped.
5. Evaluates policy and approval before touching an adapter.
6. Persists an intent record and a `running` step state before invocation, then appends an
   audit event containing IDs and an argument hash, not raw arguments.
7. Invokes the adapter with a per-step timeout, classifies the result, and runs the declared
   verifier. Adapter output is not fed back to the model in Phase 3.
8. Persists the step status and a structured report. Failures stop the plan; later steps stay
   `pending`. Completed steps are never re-executed on resume.

Retry and exception rules:

- Retryable failures only for non-side-effecting capabilities, up to `MaxAttemptsPerStep`
  (default 2). The retry bound applies to adapter exceptions as well, so a failing read-only
  step always reaches `Failed` and never remains `Running`.
- Side-effecting timeouts, adapter exceptions and uncertain outcomes are never retried; they
  become `outcome_unknown`. The attempt record, step state and run state are persisted before
  returning. Exception messages and stack details are not stored in the report or logs.
- A side-effecting intent persisted without a terminal outcome is treated as
  `interrupted_side_effect` on resume and is not replayed.
- A read-only intent interrupted before a result is recovered and retried within the limit.
- A missing verifier for a capability that requires verification fails the step with
  `verification_unavailable`; the adapter is not called twice.

Cancellation rules:

- Cancellation before the adapter is invoked is unambiguously safe and produces `Canceled`.
  The persisted intent is closed with a terminal `Canceled` attempt record.
- Cancellation during a non-side-effecting adapter invocation also produces `Canceled` and a
  terminal `Canceled` attempt record; no unresolved `Intent` remains for the step.
- Cancellation during a side-effecting adapter invocation produces `OutcomeUnknown`
  (`canceled_side_effect`), because the adapter may already have changed state. It is never
  reported as a plain `Canceled` run and is never replayed.
- If the adapter reports success but verification is interrupted, the run becomes
  `OutcomeUnknown` (`verification_interrupted`) and the structured report is retained.
- A known completed or verified step is never replaced by a generic cancellation. Canceled
  agent runs keep their structured report; `CompleteAsync` preserves `agent_execution`
  reports even when cancellation was requested.
- Durable snapshot and audit writes switch to a non-canceled token when the caller token is
  already canceled, so shutdown cannot erase a terminal or uncertain state.

Run states: `Planned`, `AwaitingApproval`, `Running`, `Verifying`, `Succeeded`, `Partial`,
`Failed`, `Denied`, `Blocked`, `Canceled`, `OutcomeUnknown`.
Step statuses: `Pending`, `AwaitingApproval`, `Running`, `Succeeded`, `Verified`, `Failed`,
`VerificationFailed`, `Denied`, `Skipped`, `OutcomeUnknown`, `Canceled`.
Attempt statuses: `Intent`, `Completed`, `Failed`, `Denied`, `OutcomeUnknown`,
`VerificationFailed`, `Canceled`. Both cancellation paths append a terminal `Canceled`
attempt record, so a canceled step never keeps an unresolved intent.

## 8. Durable state and report

No schema migration is introduced; `PRAGMA user_version` stays at 1.

- `Checkpoints.checkpoint_json` stores `{"phase":"agent","agent":<snapshot>}` while the agent
  runs. On task completion the phase is updated while the `agent` snapshot is preserved.
  On unclean-shutdown recovery the checkpoint records `{"phase":"interrupted",
  "automaticResume":false,"agent":<snapshot>}`. The snapshot contains the bounded plan,
  including plan arguments, because it is durable task state; it is stored only in the
  ACL-protected local database and is never written to logs or audit events.
- `TaskSteps` rows are upserted with agent step status names for queryability.
- `AuditEvents` receives `agent.step.intent`, `completed`, `retry`, `denied`,
  `awaiting_approval`, `approval_granted`, `approval_denied`, `intent_recovered` and
  `outcome_unknown` events with IDs and argument hashes.
- The structured report is stored in `Tasks.result_json` for both `Succeeded` and `Failed`.
  Canceled agent runs preserve their `agent_execution` report; canceled non-agent tasks
  continue to have no result, as in Phase 1. Report kind is `agent_execution` and contains
  `taskId`, `runState`, `planHash`, `summary`, per-step detail, and `completed`/`failed`/
  `pending`/`awaitingApproval` step IDs.

## 9. Runtime worker

`AgentTaskWorker` is registered only when `Agent:Enabled=true`; otherwise the Phase 1
`TaskWorker` is used. It claims queued tasks, plans, executes, and maps results:

| Agent run state | Task state |
|---|---|
| `Succeeded` | `Succeeded` |
| `Canceled` | `Canceled` |
| `AwaitingApproval`, `Denied`, `Partial`, `Failed`, `Blocked`, `OutcomeUnknown` | `Failed` with a structured report and error code |

Planning/provider failures complete the task as `Failed` with the sanitized provider or
validation error. The worker polls the queue (250 ms) and watches for cancellation requests
(100 ms). Host shutdown leaves a nonterminal task for Phase 1 restart recovery; there is no
automatic resume in Phase 3.

## 10. Model replaceability

The planner receives `IModelProvider`, a model reference and the capability registry. There
is no model-specific branch, prompt, tool name or vendor SDK in the orchestration layer.
Qwen3.5 4B remains the provisional configured model; Granite remains an alternative. The
Phase 2 stage 3 evidence (both about 62/100, neither production-approved) is not a model
selection and is not a prerequisite for deterministic runtime correctness.

## 11. Verification layers

- **Layer 1 — deterministic runtime**: predefined model responses and stub adapters; strict
  validation, policy, approval, retries, timeouts, cancellation, resume, persistence,
  sandbox confinement and composition.
- **Layer 2 — model capability**: opt-in live-model checks via `tools/Rio.AgentEval`; not run
  as part of the automated suite and not a prerequisite for Layer 1.
- **Layer 3 — model-runtime integration**: the real Ollama HTTP adapter with a fake transport
  exercises provider parsing, prompt construction, validation, execution, verification,
  durability and the worker lifecycle.
- **Layer 4 — end-to-end workflow**: goal → predefined model plan → real SQLite store and
  sandbox → verified side effect → durable task result, including approval interruption and
  resume.
