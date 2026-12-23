# RIO — Phase 1 Implementation Specification

**Status:** Phase 1 implementation/foundation accepted with documented verification limitations; see `docs/DEVELOPMENT_STATUS.md` and `docs/operations/PHASE_1_RUNBOOK.md`. The Phase 2 Stage 1 model evaluation is recorded separately in `docs/evaluations/PHASE_2_STAGE_1_MODEL_EVALUATION.md`. Phase 1 did not run live inference; the later evaluation did not integrate a model into the runtime.

## 1. Objective and inputs

Create a minimal unprivileged Windows per-user RIO host using C# and .NET 10 LTS with .NET Generic Host. It remains independent of a client process, persists task state, exposes local health/control IPC, and demonstrates provider-independent inference through the existing Ollama/Qwen3.5 4B candidate. Include a developer-only CLI test/diagnostic client that uses the named-pipe IPC. No consequential capabilities or general autonomy are enabled.

Read `AGENTS.md`, `README.md`, `docs/RIO_VISION.md`, `docs/REQUIREMENTS.md`, `docs/ARCHITECTURE.md`, `docs/architecture/FINAL_ARCHITECTURE.md`, `docs/TECH_STACK.md`, `docs/DECISIONS.md`, `docs/engineering/SECURITY_MODEL.md`, `docs/engineering/MEMORY_DESIGN.md`, `docs/engineering/TOOL_SYSTEM.md`, and this document. Stop on conflicts or unapproved decisions.

## 2. In scope

- .NET Generic Host per-user process, graceful shutdown and health.
- Current-user-only named-pipe IPC: `health`, `submit-text`, `get-task`, `cancel-task`.
- Developer-only CLI test client for those four operations. It reports useful connection, protocol, validation, and runtime errors. It communicates only through the named-pipe protocol and must not bypass runtime policy, invoke adapters itself, or call Ollama/model providers directly. This CLI is not RIO's final interface.
- SQLite schema/migrations for sessions, minimal messages, tasks, task steps, checkpoints/transitions and audit events. No credentials.
- Provider contract and Ollama HTTP adapter: health, bounded generation, streaming if supported, cancellation, timeout and typed errors.
- Qwen3.5 4B configured by exact owner-confirmed reference; code never pulls/downloads.
- One bounded reasoning turn producing clarification or typed plan proposal. No registered side-effecting capabilities; proposals cannot execute.
- Recovery of interrupted tasks to safe statuses; no automatic replay of in-flight model/tool work.
- Structured redacted logs, automated tests and updated operational docs.

## 3. Out of scope

Graphical interface, voice, Windows autostart/task registration, service/elevation, filesystem/browser/shell/application-control/external-account capabilities, **all proactive event processing, schedules, monitoring subscriptions, and notification-engine implementation**, model downloads, embeddings/RAG/vector search, cloud services, automatic memory extraction, Android/remote access, self-update, arbitrary plugin loading, automatic code execution, Python workers, and a plugin marketplace.

## 4. Proposed project structure

```text
src/Rio.Contracts/
src/Rio.Core/
src/Rio.Runtime/
src/Rio.Persistence/
src/Rio.Providers.Ollama/
src/Rio.Transport.NamedPipes/
tools/Rio.DevCli/
tests/Rio.Core.Tests/
tests/Rio.Persistence.Tests/
tests/Rio.Runtime.IntegrationTests/
```

Create no files/packages until this specification and dependency versions are approved. Contracts remain independent of Ollama, SQLite and IPC. Runtime composition root alone wires adapters.

## 5. Technology/dependency proposal

- C# / .NET 10 LTS is the primary runtime; use .NET Generic Host for the persistent per-user process. Python is not part of the initial runtime. Future specialized workers in another language may be considered only behind a separately approved, explicit, versioned process interface; there is no hybrid runtime in Phase 1.
- SQLite via Microsoft.Data.Sqlite for local transactional state and per-user ACL.
- Ollama local HTTP API via `HttpClient`; no provider SDK unless justified and approved.
- `Microsoft.Extensions.Logging` structured logging; no added logging framework initially.
- xUnit; exact versions pinned only after approval and compatibility checks.
- No UI dependency in Phase 1. A later optional WPF client is a separate process, not the runtime.

These are proposals, not installation authorization. Verify exact versions, package licenses, SDK presence, model artifact/license, and endpoint before implementation.

## 6. Contracts

### Named-pipe framing and common envelope

The CLI is a named-pipe-only client; it has no TCP/HTTP fallback and never calls Ollama directly. Exactly one request frame is processed per connection; the server writes one response and closes that connection. Frames are a 4-byte unsigned little-endian byte length followed by exactly that many UTF-8 JSON bytes. Reject zero-length or truncated frames, invalid UTF-8/JSON, and frames over **65,536 bytes** before deserialization. Reject trailing bytes observable immediately after the complete declared frame, but do not wait for or claim to detect arbitrarily delayed writes. Additional data is never interpreted as a second request. Do not allocate based on an unchecked length. Each JSON object has `protocolVersion` (initially `1`), `requestId` (client-generated unique ID), `operation`, `payload`, and `deadlineUtc`. The response echoes `protocolVersion` and `requestId` and contains `status: "ok" | "error"`, plus `result` on success or sanitized `error { code, message, retryable }` on failure. Use strict DTO parsing; never accept authorization or permission decisions from client fields.

Limits: common frame maximum **65,536 bytes**; `submit-text.text` maximum **16,384 UTF-8 bytes**; response result maximum **32,768 UTF-8 bytes**. Enforce byte lengths, not character counts. Before persistence, submissions are screened locally for common credential-like formats and rejected if detected. This conservative pattern check has false negatives and is not a guarantee that arbitrary secrets are detected. The client deadline must be in the future and no more than **10 seconds** from server receipt; reject invalid/excessive deadlines. Health, get and cancel use a 5-second client deadline. Submit uses a 5-second acknowledgement deadline; model processing has a separate deadline below. The server enforces deadlines even if the client disconnects.

Common error codes: `invalid_frame`, `frame_too_large`, `invalid_json`, `unsupported_version`, `invalid_request`, `request_not_idempotent` (submission ID reused with different text), `request_too_large`, `deadline_exceeded`, `task_not_found`, `task_not_cancellable`, `runtime_unavailable`, `provider_unavailable`, `provider_timeout`, `provider_error`, `model_output_invalid`, `storage_error`, and `internal_error`. `retryable` is advisory only; CLI must not automatically replay a request with possible side effects. For pipe connection failures/OS ACL rejection, CLI reports `runtime_unavailable` or `pipe_access_denied` locally with a safe diagnostic; no runtime response is possible when the OS rejects connection. Error messages are sanitized and contain no secrets or stack traces.

### Four IPC operations

| Operation | Request payload | Successful response result | Semantics |
|---|---|---|---|
| `health` | `{}` | `{ state: "ready" \| "degraded", runtimeVersion, storage: "ready" \| "unavailable", modelProvider: "reachable" \| "unavailable" \| "not_checked" }` | Does not invoke inference or load a model. `degraded` still returns health when possible. |
| `submit-text` | `{ clientSubmissionId, text }` | `{ taskId, taskState: "queued" }` | `clientSubmissionId` is a client-generated idempotency key. Runtime validates text, durably creates task/session and queue state in one transaction, then returns task ID. Processing is queued only after commit. Repeating the same submission ID returns the same task ID; it does not create a duplicate. If durable acknowledgement times out, CLI reports uncertain submission and retries only with the same ID. |
| `get-task` | `{ taskId }` | `{ taskId, taskState, createdUtc, updatedUtc, result?, error? }` | Reads latest persisted state/result. Result is absent until available. Does not initiate or resume processing. |
| `cancel-task` | `{ taskId }` | `{ taskId, cancellation: "requested" \| "already_requested" \| "already_terminal" }` | Persists cancellation request and signals the task. Acknowledges the request, not completion of stopping an in-flight model call. Later `get-task` reports final state. Missing task returns `task_not_found`; non-cancellable task returns `task_not_cancellable`. |

Task states are `queued`, `running`, `cancel_requested`, `succeeded`, `failed`, `canceled`, `interrupted`, and `needs_review`. Final result/error is durable and retrievable with `get-task`.

`submit-text` processing belongs to the runtime task worker, not the CLI connection. Disconnecting the CLI after submission does not cancel or stop processing. The client can reconnect and call `get-task` with the returned task ID to retrieve the same task/result. If the CLI disconnects before receiving acknowledgement, it retains/reuses `clientSubmissionId` and may safely resubmit the same text to recover the same task ID; reusing that ID with different text returns `request_not_idempotent`. A request deadline or pipe disconnect cancels that IPC wait, not a task already durably accepted. For health/get/cancel, disconnect/deadline cancels only the request handler; explicit `cancel-task` is the only Phase 1 way to request task cancellation.

Developer CLI operations are limited to the four IPC operations above. It is an unprivileged client, does not own runtime state or policy, does not execute capabilities, and has no provider credentials/configuration or direct provider access. When the pipe cannot connect, it reports that the runtime is unavailable and gives a non-destructive diagnostic (for example, verify that the host is running); it must not silently start the runtime or alter settings.

### Named-pipe trust boundary

The pipe's current-user ACL prevents connection by other Windows accounts under the configured ACL. It does **not** isolate the runtime from malicious or compromised processes running as the same Windows user; such processes may have the user's access rights. The named pipe is not a complete security sandbox or defense against same-account malware. Validate every request and enforce input limits, task ownership, policy and permissions inside the runtime. The CLI is not trusted to authorize actions. Phase 1 exposes no capability execution regardless of client identity. Do not claim the pipe alone provides human-operator authentication, integrity against same-user processes, or process isolation.

Task record: task/session IDs, source, goal, status, timestamps, policy version, checkpoint and cancellation state. Each transition records prior/new state, reason and correlation ID. Do not persist secrets. Default to normalized validated model output, not raw output, unless private content is necessary.

Phase 1 does not implement proactive event processing of any kind: no schedules, timers, monitoring subscriptions, event ingestion, relevance/ranking pipeline, or notification engine. These remain future RIO architecture requirements described in `FINAL_ARCHITECTURE.md` and the roadmap; no monitor is created or run in this phase.

Model contract follows `IModelProvider` in `FINAL_ARCHITECTURE.md`, with strict budgets, cancellation/deadline, provenance labels, proposed-call representation and typed provider errors. Provider adapter cannot access persistence, policy, task execution or OS capabilities.

### Bounded reasoning response

Each `submit-text` task may perform exactly one reasoning turn and return one of these strict, versioned discriminated JSON structures:

```json
{
  "schemaVersion": 1,
  "kind": "clarification",
  "summary": "Short explanation of missing information",
  "questions": ["One focused question"]
}
```

```json
{
  "schemaVersion": 1,
  "kind": "plan_proposal",
  "summary": "Proposed outcome",
  "steps": [
    {
      "stepId": "step-1",
      "description": "Human-readable proposed step",
      "dependsOn": [],
      "expectedOutcome": "Observable intended outcome"
    }
  ]
}
```

Bounds: input text at most **16,384 UTF-8 bytes**; complete serialized model request/context at most **32,768 UTF-8 bytes**; normalized structured model response at most **8,192 UTF-8 bytes**; at most **5 clarification questions**, **8 plan steps**, and **1,024 UTF-8 bytes** per text field. Enforce the output cap while reading/streaming, before parsing or buffering an unbounded body. Reject empty required fields, duplicate step IDs, unknown schema versions/fields, invalid dependency references/cycles, and output beyond limits. Each task receives one logical reasoning turn, with a **60-second total task deadline**, at most **30 seconds per attempt**, and no more than **two attempts total**. The second attempt is allowed once only as a format/schema repair for malformed output, with schema/error category feedback and the same bounded input; it is not another planning step. No retries for cancellation or arbitrary provider failures. There is no open-ended reasoning/agent loop.

Cancellation propagates from persisted task state through the execution token to the provider where supported. If the provider cannot stop promptly, discard late output and do not publish it as success; preserve cancellation/failure status. Deadline expiry becomes `provider_timeout`/failed unless cancellation was requested, in which case final state is `canceled`.

Malformed output is never treated as executable instructions. After the single bounded repair attempt, persist `model_output_invalid` and expose a sanitized error through `get-task`. A valid `plan_proposal` is informational only: Phase 1 has no executable capabilities, performs no side effects, and never treats model output as authorization or approval. Neither response structure includes capability calls.

## 7. Recovery and operation

Boot acquires single-instance mutex, validates/migrates DB transactionally, marks prior process unclean, classifies nonterminal tasks interrupted/needs-review, then starts IPC. Phase 1 does not automatically resume any task. Graceful shutdown rejects new work, cancels inference, checkpoints state, drains DB writes and closes handles. Optional Windows startup, long-running background operation after login, crash restart, and safe continuation of eligible tasks remain long-term RIO requirements; autostart/restart setup and task resumption are explicitly later-phase work, not abandoned requirements.

No autostart is configured. Manual start/stop is required. Future login/restart configuration requires a separate specification with exact settings and owner approval. Later safe task continuation must follow the restart classification in `FINAL_ARCHITECTURE.md`; consequential work with uncertain external outcomes must never be blindly replayed.

## 8. Security/privacy

- Standard user only; no service, admin, network listener or arbitrary shell.
- No secrets in config/source/prompts/database/logs/test snapshots.
- Strict IPC parsing and size/deadline limits.
- Model output is untrusted; no tool execution in Phase 1.
- No automatic transcript-to-memory promotion.
- Data under app-specific per-user directory; document retention/deletion.
- Cancellation does not imply rollback of requests already accepted by Ollama; discard late output and persist canceled/unknown state.

## 9. Required tests and acceptance

Automated tests: task transition/invalid transition; malformed/schema-invalid/oversized output and repair-attempt cap; provider timeout/unavailable/cancellation/late result; persistence migration/rollback/recovery/duplicate task IDs; all four IPC DTOs, invalid operation/version, framing/oversized frames, deadline and cancellation; repeated submission ID returns same task while changed payload is rejected; submit/disconnect/reconnect/get and cancel acknowledgement/final state; CLI runtime-unavailable and sanitized request errors; secret redaction/audit completeness. Deterministic provider tests may use a local fake HTTP server, explicitly not represented as the actual model. Manual opt-in existing-model smoke test records exact tag, health, latency, memory observations if available and validation; skip with reason if unavailable. Verify Phase 1 contains no event source, scheduler/monitor subscription or notification engine.

Acceptance criteria:
1. Host starts and reports health without loading a model.
2. Client disconnect does not stop host; explicit stop exits cleanly.
3. Only current-user IPC is accepted; invalid/oversized/unknown messages fail safely.
4. Text request creates durable session/task state; restart preserves and classifies it.
5. Provider is replaceable behind a contract; Ollama details do not leak into Core.
6. Provider failures/timeouts/cancellation are distinct and cannot create executable action.
7. Model output cannot authorize or execute a capability.
8. Logs/audit omit secrets and meet privacy requirements.
9. Required automated tests pass; manual model test result is honest.
10. No startup task, system setting, paid service, extra model or unapproved dependency is introduced.
11. Developer CLI health/submit/status/cancel operations use named-pipe IPC only; clear errors are displayed when runtime/requests fail; CLI cannot bypass policy or call the provider directly.
12. `submit-text` durably creates one idempotent task and returns its task ID before asynchronous processing; client disconnect does not stop processing; reconnecting with task ID retrieves the same task/result.
13. IPC framing, operation schemas, limits, deadlines, cancellation acknowledgement semantics, common errors, and current-user ACL limitations are enforced/documented; the pipe is not claimed to isolate against same-user processes.
14. Reasoning returns only the bounded clarification or plan-proposal schema, within specified byte/count/time/retry limits; no open-ended loop, capability execution, side effect, or model-based authorization occurs.
15. No proactive event processing, schedules, monitoring subscriptions, or notification engine is implemented in Phase 1.

## 10. Manual test and report

After approval and implementation: start host; query health; submit benign text; inspect task; disconnect/reconnect client and retrieve task; stop/restart and verify state; exercise cancellation and unavailable-model path. Run one explicit existing-model smoke test only after confirming exact artifact. No Windows startup configuration in Phase 1.

Final report follows `docs/IMPLEMENTATION_PROTOCOL.md` sections A–L and includes exact commands, versions, skipped tests, diff/security review, manual results and acceptance evidence.

## Current Phase 1 acceptance evidence

Owner classification: **Implementation successful; foundation accepted with documented verification limitations.** This is not a declaration that every Phase 1 criterion is fully verified or that the phase is fully acceptance-complete.

| # | Status | Evidence / remaining limitation |
|---|---|---|
| 1. Host health without model load | Pass | Process test `HostStartsAndReportsDegradedHealthWhenOllamaIsUnavailable`; no inference. |
| 2. Client disconnect and full-host shutdown | Pass (manual) | Owner started the foreground runtime, checked health, submitted and retrieved a task, sent Ctrl+C, observed shutdown, restarted against the same database, and retrieved the original `provider_unavailable` result. Task `6a85c7b494f4404988d3f3437cd7d059`. Full-host Ctrl+C is not automated. |
| 3. Current-user IPC and invalid messages | Partial | Current-user-only pipe and malformed-frame tests exist. Cross-account denial was not tested; same-user processes are not isolated. |
| 4. Durable state and interrupted-work recovery | Pass | `ProcessRestartClassifiesInFlightTaskAndDoesNotResumeIt` uses a forced process termination and verifies interruption/no replay. |
| 5. Provider replacement and Core boundaries | Pass | Project boundary checks and successful solution build. |
| 6. Provider failure, timeout, cancellation, late output | Pass | Automated fake-provider/fake-HTTP and cancellation tests; no live model call. |
| 7. No model authorization or capability execution | Pass | Phase 1 has no capability execution path. |
| 8. Logging, audit, and secret handling | Partial | Common credential patterns are rejected before persistence; arbitrary-secret detection is not guaranteed. |
| 9. Required tests and model verification | Partial | Automated suite passes; live inference has not been performed and owner/manual acceptance remains subject to the listed limitations. |
| 10. No unapproved startup/system changes | Pass | No autostart, service, elevation, or system configuration was added. |
| 11. CLI operations and error paths | Partial | Manual health/submit/get/reconnect checks passed; remaining automated CLI edge-case coverage is incomplete. |
| 12. Idempotent durable submit and reconnect | Pass | Same-key retry and changed-payload rejection were manually checked; owner also verified retrieval of the original task result after restart. |
| 13. Framing, deadlines, and pipe security | Partial | Framing/deadline tests exist. Cross-account denial remains untested; arbitrarily delayed trailing writes are not detected or claimed detectable. |
| 14. Bounded reasoning and retry limits | Partial | Output, input, count, and repair-bound tests pass; remaining deadline edge-case automation is incomplete. |
| 15. No proactive processing | Pass | No proactive scheduler, monitor, or notification flow was introduced. |

See `docs/DEVELOPMENT_STATUS.md` and `docs/operations/PHASE_1_RUNBOOK.md` for current verification details. Live model inference remains unperformed. Phase 1 is not represented as fully acceptance-complete.
