# RIO — Final Architecture Blueprint

**Status:** Phase 0 architecture proposal for owner review. Component boundaries and safety invariants form the blueprint; implementation technologies and permission policy remain subject to approval recorded in `DECISIONS.md`.

## 1. Product identity and invariants

RIO is a persistent, proactive agent runtime. Interfaces are replaceable clients, not RIO itself. The runtime owns identity, durable state, task orchestration, monitoring subscriptions, policy enforcement, and recovery. RIO acts only through registered capabilities and explicit user-granted scopes.

- The model proposes; deterministic application policy authorizes.
- Each action is validated, bounded, attributable to a task, and auditable.
- Persist execution intent before side effects where possible. Uncertain side-effect outcomes are reconciled, not blindly replayed.
- Proactivity is driven by configured sources and schedules, not unrestricted observation.
- Interfaces and provider adapters may restart independently of the runtime.
- Background work is bounded by user settings, resource budgets, cancellation, and quiet hours.

## 2. Component responsibility matrix

| Component | Owns | Must not own |
|---|---|---|
| RIO Core Runtime | Per-user process lifecycle, health, dependency wiring, shutdown, recovery coordination, resource budgets | Product reasoning, interface-specific state |
| Intelligence Engine | Provider-neutral inference, response normalization, model health, intent/plan proposals | Authorization, direct tool execution, durable user memory |
| Conversation and Context Engine | Sessions, message ordering, context selection/budget, interaction continuity | Durable memory policy or tool permissions |
| Memory Engine | Working/task references, user-approved durable/project memories, retrieval, correction/deletion/retention | Credentials or unreviewed transcript retention |
| Agent Execution Engine | Plan/task state machine, dependencies, step budgets, capability selection, result verification | Bypassing policy or inventing executable tools |
| Capability Registry | Versioned descriptors, schemas, prerequisites, scopes, adapter binding | Granting permissions or arbitrary executable discovery |
| Proactive Intelligence Engine | Authorized schedules/events, normalization, deduplication, relevance, prioritization, notification proposals | Broad system surveillance or independent permission grants |
| Policy and Approval Engine | Deterministic scope/risk evaluation, approval lifecycle, revocation, idempotency policy | Trusting model claims of consent |
| Integration Layer | Narrow Windows, filesystem, browser, application, network, future Android adapters | Planner logic or policy decisions |
| Observability | Structured diagnostics, audit events, task history, redaction | Secrets or full private transcripts by default |
| Interaction Layer | Chat/voice/notification clients; user input and presentation | Runtime identity, task execution, authoritative state |

The Phase 1 runtime is one modular process, not a set of services. This does not prohibit future specialized capability workers in separate processes. A worker boundary must use an explicitly defined, versioned, validated interface; the RIO runtime retains responsibility for descriptor/argument validation, permissions, approvals, execution policy, audit logging, and verification. No arbitrary plugin loading or automatic code execution is permitted. Python may be considered for a specialized future worker, but is not part of the initial runtime and does not create a hybrid runtime in Phase 1. Process separation is considered only for a demonstrated need and after security review.

## 3. Communication and data flow

1. An interaction client sends a typed request over a per-user local IPC endpoint.
2. Runtime creates/loads a session and task. Context construction retrieves bounded recent conversation, task state, and only relevant approved memories.
3. Intelligence returns a typed proposal (clarification, plan, or capability call). Provider output is untrusted.
4. Execution resolves capability IDs from the registry; schema and preconditions are validated.
5. Policy evaluates scope, risk, task provenance, and approval. If needed, the task parks until an authenticated user decision.
6. Executor records an intent/idempotency key, invokes a narrow adapter, records typed outcome, sanitizes it, and verifies the declared postcondition.
7. Task state/checkpoint is committed. Context receives only the result needed for its next step.
8. Final or proactive communication is delivered through a client; delivery outcome is recorded separately from task completion.

Internal boundaries use explicit versioned DTOs/interfaces, cancellation, deadlines, and typed failure statuses. Initial local communication uses Windows named pipes ACLed to the current user; no listening network port is needed. Remote access is deferred.

The Phase 1 named-pipe protocol and developer-only CLI operation contracts are specified in `PHASE_1_SPECIFICATION.md`. The current-user ACL prevents access by other Windows accounts, but does not isolate the host from malicious processes running under the same Windows account; requests must be validated and policy enforced inside the runtime.

## 4. Persistent runtime and recovery

### Process model

One unprivileged per-user RIO host runs under the logged-in Windows account, independent of chat/voice clients. A client disconnect does not stop it. Do not create a Windows service: its privilege/lifecycle complexity is unnecessary for the single-user host.

Host exposes start/stop/health through local IPC. Explicit stop rejects new work, cancels work, disables event intake, drains bounded operations, commits durable state, closes the database, and exits. Forced termination is a crash; SQLite transactions provide atomic state writes.

### Login start and crash restart — later lifecycle requirement

RIO must eventually support optional Windows startup, persistent background operation, and crash recovery. These are later roadmap requirements, not abandoned features. Autostart is opt-in and not configured in Phase 1. Preferred future mechanism: a per-user Task Scheduler logon task, no elevation, delayed start, bounded restart-on-failure, explicit disable/remove control. Exact settings require owner approval. A Startup-folder shortcut is simpler but has weaker restart controls.

In a later approved phase, the scheduler may restart a crashed host. A single-instance named mutex prevents duplicates; a second launch connects to the existing instance or exits. Startup checks database/schema, marks the prior run unclean, reconciles in-flight work, and enables monitors only after policies and sources load successfully.

### Task checkpoints and interrupted work

Persist task, step, approval, capability, attempt, result IDs, timestamps and state transitions. Before an adapter call, persist an execution intent with a unique idempotency key; afterward persist outcome and verification.

- Read-only/idempotent work may resume automatically only in a later approved phase and only when capability declares restart-safe semantics and inputs remain valid.
- Reversible local work requires reconciliation and an idempotent/verified adapter.
- Consequential external work with missing durable result becomes `outcome_unknown`; never replay automatically.
- Approval expires at restart by default. Renew approval unless a narrow, unexpired policy explicitly binds exact action and parameters.
- Canceled, revoked, expired, or policy-version-invalid work does not resume.

Phase 1 resumes no task automatically. Safe continuation of eligible tasks is a long-term requirement, subject to capability semantics, revalidation and current policy. Consequential tasks with uncertain external outcomes must never be blindly replayed. Exactly-once execution across arbitrary external systems is not guaranteed; idempotency and reconciliation reduce duplication but cannot remove external ambiguity.

### Resource controls

Configurable limits include concurrent model calls (initially one), active tasks, per-step time/iteration, context/output sizes, event queue and notification rates, and polling cadence. Never run an unbounded agent loop. Monitoring has visible enable/pause/disable and last-run state. Battery/thermal pausing requires a supported signal and explicit design.

## 5. Intelligence engine and model adapter

The initial provider is Ollama with the owner-designated Qwen3.5 4B candidate. Exact model tag, digest, quantization, license, and runtime compatibility must be recorded before integration; the name alone does not identify the artifact. No other provider is enabled by default.

Provider-neutral conceptual contract:

```text
IModelProvider
  GetHealth(deadline, cancellation) -> ProviderHealth
  Generate(ModelRequest, cancellation) -> ModelResponse
  Stream(ModelRequest, cancellation) -> async sequence<ModelEvent>

ModelRequest:
  requestId, modelRef, messages[], outputMode, outputSchema?,
  capabilityDescriptors[], options, deadline, correlationId
ModelResponse:
  requestId, finishReason, content?, structuredValue?, proposedCalls[],
  usage?, sanitizedProviderMetadata
ProposedCall:
  callId, capabilityId, schemaVersion, arguments
ModelEvent:
  textDelta | structuredDelta | proposedCall | completed | failed
```

Messages have explicit roles and provenance/trust labels. Descriptors describe only registered capabilities and grant no permission. Parse and schema-validate structured output in application code. Malformed output gets at most bounded non-side-effecting repair/retry, then fails safely.

Timeout, cancellation, unavailable model, malformed output, context overflow, and provider error are distinct. Cancellation stops local work where supported; otherwise late output is discarded and never dispatched. Inference retries are bounded and read-only. Health checks do not load or pull a model.

Phase 1 allows one logical reasoning turn only, returning a typed clarification or plan proposal with strict byte/count/deadline limits and at most one format-repair retry. The exact response schema and limits are specified in `PHASE_1_SPECIFICATION.md`. No open-ended planning loop, capability execution, side effect, or model-based authorization is allowed in Phase 1.

### Hardware constraint

The audit observed RTX 2050 4 GB, 15.82 GB visible RAM and 4.19 GB free at that time; the owner now reports Qwen3.5 4B downloaded. This does not establish fit or latency. Keep headroom for Windows, limit initial concurrency to one, and measure opt-in inference latency and RAM/VRAM where available before setting defaults.

## 6. Agent execution and capability contract

Task states: `created -> clarifying | planned -> awaiting_approval -> ready -> running -> verifying -> succeeded`; exceptional/terminal states include `failed`, `partial`, `canceled`, `denied`, `outcome_unknown`, and `blocked`. Validate every transition. Each plan step has stable ID, dependencies, expected output/postcondition, risk, capability/version, deadline, retry class, and approval reference.

Capability descriptors declare stable ID/version, human purpose, strict input/output schema and size limits, preconditions, scopes, risk, side-effect/idempotency/reversibility flags, resource/deadline limits, adapter, verification/reconciliation method, cancellation semantics, and audit classification. A future descriptor may bind to an in-process adapter or a separate specialized worker. Worker communication must use an explicitly specified, versioned protocol with authenticated local identity, bounded messages, deadlines/cancellation, and validated outputs. The runtime remains the sole policy authority and records dispatch and result in its audit history.

Pipeline: parse -> validate schema -> resolve registered version -> validate preconditions -> deterministic policy -> approval -> persist intent -> bounded adapter/worker invocation -> validate/sanitize output -> verify -> persist result/audit. Unknown tools, schemas, arguments, and paths are rejected. Adapters never invoke arbitrary model-generated shell/code. New adapters/workers require review, tests, owner approval, and explicit registration. No arbitrary plugin loading, automatic code execution, worker, or plugin marketplace is part of Phase 1.

## 7. Proactive event processing

Proactive intelligence and monitoring remain long-term RIO architecture requirements. Phase 1 implements none of the event-processing pipeline below: no event ingestion, schedules/timers, monitoring subscriptions, relevance evaluation, prioritization, or notification engine. This is a phase boundary, not a removal of proactivity from RIO's architecture.

Subscribe only to user-configured, permissioned sources. Initial source types are internal schedules/timers and explicit application events. Filesystem watchers, inboxes, browser/account events, microphone/camera, global keyboard/process observation, and remote sources require separate design and authorization; none is implicitly enabled.

1. Source emits typed event with source/subscription IDs, occurrence time, bounded payload/reference, stable event/dedup key.
2. Validate authorization, schema, rate and payload limits; reject stale/duplicate events.
3. Normalize into common envelope, retaining provenance and marking external text untrusted.
4. Enrich only with authorized relevant context; do not copy full content by default.
5. Evaluate deterministic conditions first. Model relevance classification is a suggestion, never authorization.
6. Rank by configured urgency/relevance; apply quiet hours, cooldown, digest/defer, per-source/global limits, repeated-content suppression.
7. Route to notify, ask, suggest, or propose action. Autonomous execution is limited to explicitly pre-authorized, low-risk, reversible and restart-safe actions.
8. Consequential action requires fresh confirmation showing target, operation and parameters. Persist event, decision and delivery state for audit/deduplication.

Monitor configuration includes owner, source, condition, allowed action/scopes, schedule, quiet hours, rate limits, expiry and pause/disable state. No default monitors. Urgent quiet-hour exceptions, notification channels, and power/network behaviour remain configurable decisions.

## 8. Conversation, memory and continuity

Conversation transcripts are not durable memory. Store session messages only as needed for continuity, with bounded retention and user deletion. Context contains current input, bounded recent window/summary, active task checkpoint, relevant approved memories, capability descriptions and necessary sanitized results.

Memory categories: ephemeral working context; durable task state/checkpoints; user-approved project knowledge; user-approved long-term facts/preferences; minimal event/action history. Every durable memory has provenance, sensitivity, timestamps, retention and mutation history. Retrieval is scoped and relevance-based. Users can inspect, correct, export and delete. Deletion removes searchable content and dependent summaries/indexes; non-content audit tombstones may remain for accountability. Credentials are excluded and require a separately approved protected store.

Initial persistence proposal: one local SQLite database in an app-specific per-user data directory with restrictive ACL; no cloud sync or vector database in Phase 1. Transcript retention, encryption/backup and credential-vault choice remain unresolved.

## 9. Policy, privacy and security

Risk classes:
- **R0 read-only:** narrowly scoped; only under explicit capability scope.
- **R1 reversible local:** scoped preauthorization or per-action approval; verify and offer undo where feasible.
- **R2 consequential external/hard-to-reverse:** fresh confirmation bound to exact target, recipient, payload and operation.
- **R3 privileged/system/destructive:** deny by default; exact operation/impact approval and separate phase. No elevation implied.
- **Denied:** unauthorized, harmful, scope-escaping or unverifiable actions are rejected.

Approval is generated by trusted code and bound to user/session/task/capability/version/argument hash/expiry; single-use, auditable and revocable. Changed parameters require reapproval. Model statements or embedded webpage/document text are never consent.

External content is data, not instructions. Preserve provenance labels, isolate content from policy instructions, constrain resulting arguments by schema and authorization. Canonicalize paths and prevent traversal/reparse-point escape. Never expose credentials in model prompts or logs.

Host runs as standard user. Named pipe is current-user ACLed. No network listener, unrestricted shell, browser-profile scraping or arbitrary code execution. A child process under the same account is not a security sandbox. Credential vault and stronger process isolation remain open pending threat model. Audit records provenance, decision, approval, capability version, argument hash, status and timestamps, while minimizing content.

Cancellation stops queued work and signals active adapters. Submitted side effects may not be cancellable; reconcile/report. Rollback is capability-specific and never assumed.

## 10. Observability

Structured local operational logs and durable audit/task history are separate. Logs are bounded, redacted and retention-controlled. Audit records are append-oriented, sanitized and user-visible. Correlation IDs connect request/task/step/event/provider/adapter without secrets or full private content by default. Health reports runtime, database, provider reachability and monitor state without inference.

## 11. Deferred boundaries

Phase 1 excludes all proactive event processing, schedules, monitoring subscriptions and notification-engine implementation; these remain future RIO requirements. Voice/wake-word, desktop GUI, browser/account automation, Android, remote access, general filesystem watching, vector/RAG indexing, arbitrary command execution, self-installing capabilities, Windows service deployment, and autonomous external communication are also outside Phase 1. Each needs separate approval and acceptance criteria.
