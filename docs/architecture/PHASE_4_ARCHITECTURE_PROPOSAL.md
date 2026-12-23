# RIO — Phase 4 Architecture Proposal

> **SUPERSEDED (2026-12-12).** This document is retained as historical design material only. The
> authoritative Phase 4 contract is `docs/architecture/PHASE_4_SPECIFICATION.md` revision 1.0.
> Where the two documents differ, the specification governs. Nothing below creates a current
> requirement, and the proposal's open questions are not approved merely because they appear here.

**Status: SUPERSEDED — historical proposal; not authoritative and not approved as-is.**
**Superseded by:** `docs/architecture/PHASE_4_SPECIFICATION.md` (revision 1.0, 2026-12-12).
**Revision:** 2.2
**Date:** 2026-12-11
**Author role:** repository analyst / architecture proposal only.
**Implementation:** none. This document does not authorize code, schema, dependency, configuration,
or system changes. Every decision below is PROPOSED unless an existing decision is cited as
APPROVED.

This proposal is prepared for owner and architecture-reviewer decision. It describes what Phase 4
could build, why, the alternatives, the risks, and how each part would be tested. It deliberately
does not redefine RIO's vision and does not approve its own decisions.

Status legend used in this document:

- **EXISTING / APPROVED** — present in the repository or already recorded as approved.
- **PROPOSED** — recommended by this proposal; requires owner approval.
- **OPEN** — requires an owner/product/security decision before implementation.
- **DEFERRED** — explicitly not part of the proposed Phase 4 implementation.

### Revision history

| Rev | Date | Change |
|---|---|---|
| 1 | 2026-12-11 | Initial proposal: memory, context, continuity, approvals, proactive, capabilities. |
| 2 | 2026-12-11 | Adds durable experience/task-history memory, a first-class artifact registry, deterministic automatic-retention policy, embedding-independent retrieval, autonomous permission model, contextual proactive intelligence, and a reordered implementation plan. |
| 2.1 | 2026-12-11 | Architecture-review corrections: experience identity/idempotency, artifact deletion and tombstone semantics, simulated-vs-real verification stages, memory epistemic classification, numerical retrieval thresholds, detailed migration acceptance procedure, and cross-domain deletion propagation. |
| 2.2 | 2026-12-11 | Final corrections: deterministic `experience.created` audit identity, online-backup-first migration with SHM non-dependency, operation-scoped tombstone idempotency, and long-term experience retention without a universal expiry. |

Revision 2.2 keeps the reviewer-accepted Revision 2 design and implementation sequence. It corrects
identity, backup and retention semantics and is the final proposed correction before approval. It
does not change any recorded approval status.

---

## 0. Reading guide and phase-numbering note

RIO's roadmap numbering and the implementation numbering are not aligned:

- `docs/ROADMAP.md` labels **Phase 3 = Memory and continuity** and **Phase 4 = Proactive engine
  foundation**.
- The repository's implemented **Phase 3 = agent orchestration foundation**
  (`docs/architecture/PHASE_3_SPECIFICATION.md`), which corresponds mostly to the roadmap's
  **Phase 2** themes plus a sandbox capability pack.
- `DECISIONS.md` D-019 already records this mismatch as a PROPOSED sequencing question.

This proposal uses **"Phase 4" to mean the next approved implementation phase**, not a silent
renumbering of the roadmap. It recommends resolving the numbering as an explicit owner decision
(see §23). Where the roadmap's "Phase 4 proactive engine" is meant, it is called the **proactive
foundation**.

---

## 1. Executive summary

### 1.1 What exists today (verified in the repository)

RIO currently has a working, tested **orchestration foundation**:

- A single unprivileged per-user .NET 10 Generic Host (`Rio.Runtime`).
- SQLite schema v1 with tasks, sessions, messages, task steps, checkpoints, state transitions and
  audit events (`Rio.Persistence/SqliteDatabase.cs`).
- Current-user named-pipe IPC with four operations: `health`, `submit-text`, `get-task`,
  `cancel-task` (`Rio.Contracts/Protocol.cs`, `Rio.Transport.NamedPipes`).
- A provider-neutral `IModelProvider` and an Ollama HTTP adapter.
- A strict `action_plan` contract, deterministic validator, topological scheduler, capability
  registry, adapter registry, verifier registry, deterministic policy and execution orchestrator
  (`Rio.Agent`).
- An opt-in `AgentTaskWorker`; the Phase 1 `TaskWorker` remains the default.
- A sandbox-only capability pack (`workspace.*`, `notifications.draft`) confined to an in-memory
  `/sandbox`.
- Durable step/attempt state and structured `agent_execution` reports stored in the existing
  checkpoint/`TaskSteps`/`AuditEvents` structures without a schema bump.

### 1.2 What is missing

The foundation is intentionally incomplete. Phase 4's product requirements expose eight connected
gaps:

1. **No memory engine.** `Messages` stores one user message per task; there is no durable memory,
   extraction, consolidation, contradiction handling, retrieval, or user correction/export/delete.
2. **No experience history.** Completed tasks leave only a task row, a plan/step snapshot and a
   single completion message. There is no durable index of what RIO did, why, what it produced, what
   was decided, and what remains outstanding.
3. **No artifact index.** RIO cannot answer "where is the PDF I made three months ago?" because it
   does not record produced, downloaded, modified or referenced files independently of a task row.
4. **No context assembly.** Planning receives only the goal and capability descriptors. There is no
   bounded conversation window, project context, retrieved memory, experience history, artifact
   context, token budget, or ranking.
5. **No automatic task continuity.** Startup recovery deliberately marks unfinished tasks
   `interrupted` and never resumes them. There is no resume eligibility, context reconstruction, or
   reconciliation path.
6. **No approval channel.** `NoApprovalGate` returns `NotProvided`; approval-required work ends as a
   failed task. There is no durable approval request, expiry, decision, revocation, or resume, and
   no model of pre-authorized autonomy.
7. **No proactive engine.** There is no event envelope, subscription, scheduler, deduplication,
   contextual relevance, quiet-hours, notification pipeline, or follow-up tracking.
8. **No capability evolution or acquisition path.** Descriptors are compile-time and narrow; there
   is no version/deprecation policy, scope model, health/prerequisite model, or reviewed acquisition
   workflow for future capabilities.

### 1.3 Proposal in one paragraph

Build Phase 4 as a **modular memory, experience and continuity layer around the existing
deterministic runtime**, not as a new autonomous loop:

- Add a provider-neutral **memory domain** (`Rio.Memory`) and a SQLite-backed store with versioned
  migrations, provenance, status/validity, links, optional embeddings, FTS keyword search, and
  user-visible inspection/correction/export/deletion.
- Add a **durable experience index** that records each meaningful task as a historical experience:
  objective, timestamps, references, execution summary, outcome, decisions, artifacts and follow-up
  obligations. Experience records are first-class and outlive the task's working state.
- Add a **first-class artifact registry** (`Rio.Artifacts`) that tracks files and URIs RIO creates,
  downloads, modifies or deliberately references, with identity, hash, location, provenance,
  verification state, permitted extracted text and summaries. Metadata is durable; file bytes stay
  at their source and are never assumed to exist.
- Add **context assembly** (`Rio.Context`) that builds a bounded, ranked, provenance-labelled
  context from task state, recent conversation, memory, experience history, artifacts, project
  knowledge and step results.
- Add **deterministic automatic retention**: routine preferences, decisions, outcomes, experiences
  and artifact metadata are stored automatically by policy, without per-item approval. Sensitive
  data is restricted; credentials are never stored as memory.
- Add **retrieval that does not depend on embeddings**: lexical/FTS, entity/alias, temporal,
  experience, artifact and bounded graph traversal, with optional semantic vectors as an
  enhancement only.
- Add **durable approval lifecycle and IPC v2**, plus **narrow pre-authorized scopes** so routine
  R0/R1 work stays autonomous while consequential, privileged, installation and upgrade actions
  require explicit owner approval.
- Add **recovery/resumption policy** so only eligible tasks resume; uncertain side effects never
  replay.
- Add a **proactive foundation** that interprets events against memory, active tasks, historical
  experiences, deadlines/obligations and priorities, with importance scoring, deduplication,
  suppression, follow-up state and audit. No real external source adapter is implemented in Phase 4.
- Evolve the **capability descriptor** with scopes, version/deprecation, idempotency/restart-safety,
  prerequisites and verification/reconciliation metadata. Capability **acquisition** remains
  design-only and requires owner approval before installation.
- Keep the model a proposal source. Memory extraction, relevance and summaries may use a model, but
  storage, authorization, retrieval filtering, budget enforcement, approval and execution remain
  application-owned.

### 1.4 Explicit non-goals for Phase 4

- No real Windows file/process/registry/service/network capability.
- No shell, browser automation, email/messaging sending, or external account integration.
- No real event-source adapter (email, calendar, filesystem watcher, browser, microphone/camera).
- No autonomous external action.
- No arbitrary plugin loading, code execution, marketplace, or self-installation.
- No production model selection or model download.
- No UI beyond the developer CLI and minimal typed IPC; no voice.
- No cloud sync, hosted vector database, or paid service.
- No Windows startup/service/elevation configuration.
- No duplication of file bytes into a RIO content store in Phase 4 (see §9.6).

### 1.5 Summary of revision 2, 2.1 and 2.2 additions

| Requirement | Where addressed |
|---|---|
| Durable experience/task-history memory | §8, tables in §8.3, retention in §8.5 |
| Experience identity and idempotency (2.1) | §8.3, §8.6, §18.3 |
| Creation audit identity (2.2) | §8.3.1, §18.3, §18.4 |
| First-class artifact index | §9, tables in §9.3, lifecycle in §9.4–§9.7 |
| Artifact deletion, tombstones, verification stages (2.1) | §9.4.1, §9.4.2, §9.6, §16.5 |
| Operation-scoped tombstone idempotency (2.2) | §9.4.2, §9.8 |
| Automatic memory without approval fatigue | §10, policy table §10.4, updates §10.7 |
| Epistemic classification and evidence (2.1) | §10.2 |
| Long-term recall without embeddings | §11, modes §11.2, evaluation §11.7 |
| Numerical retrieval thresholds (2.1) | §11.7 |
| Autonomous operation and narrow pre-authorization | §13, scope grants §13.4 |
| Contextual proactive intelligence | §14, correlation §14.4, follow-ups §14.6 |
| Reorganized implementation order | §20 |
| Migration acceptance procedure (2.1/2.2) | §19.3, §19.4 |
| Long-term retention policy (2.2) | §8.5 |
| Updated register/questions/appendices | §22, §23, §24–§26 |

---

## 2. Repository investigation

### 2.1 Documents inspected

`AGENTS.md`; `README.md`; `docs/RIO_VISION.md`; `docs/REQUIREMENTS.md`; `docs/ARCHITECTURE.md`;
`docs/TECH_STACK.md`; `docs/DEVELOPMENT_STATUS.md`; `docs/DECISIONS.md`; `docs/ROADMAP.md`;
`docs/architecture/FINAL_ARCHITECTURE.md`; `docs/architecture/PHASE_1_SPECIFICATION.md`;
`docs/architecture/PHASE_3_SPECIFICATION.md`; `docs/engineering/MEMORY_DESIGN.md`;
`docs/engineering/SECURITY_MODEL.md`; `docs/engineering/TOOL_SYSTEM.md`;
`docs/PHASE_3_IMPLEMENTATION_REPORT.md`.

### 2.2 Source and schema inspected

`Rio.Contracts/Protocol.cs`; `Rio.Core/TaskRepository.cs`; `Rio.Core/TaskState.cs`;
`Rio.Persistence/SqliteDatabase.cs`; `Rio.Persistence/SqliteTaskRepository.cs`;
`Rio.Persistence/SqliteAgentExecutionStore.cs`; `Rio.Agent/Capabilities.cs`;
`Rio.Agent/AgentPorts.cs`; `Rio.Agent/AgentPolicy.cs`; `Rio.Agent/AgentPlan.cs`;
`Rio.Agent/AgentExecution.cs`; `Rio.Agent/AgentPlanValidator.cs`;
`Rio.Agent/AgentPlanHashing.cs`; `Rio.Agent/AgentPlanner.cs`;
`Rio.Agent/AgentOrchestrator.cs`; `Rio.Capabilities.Sandbox/SandboxCapabilities.cs`;
`Rio.Capabilities.Sandbox/SandboxWorkspace.cs`; `Rio.Runtime/Program.cs`;
`Rio.Runtime/RuntimeServices.cs`; `Rio.Runtime/AgentRuntime.cs`;
`Rio.Runtime/AgentServiceCollectionExtensions.cs`; `Rio.Runtime/appsettings.json`.
Test project layout and the existing test files were inspected by name; the suite was **not**
re-run for this proposal.

### 2.3 Verified facts that constrain the design

1. **`PRAGMA user_version` is 1.** `SqliteDatabase.InitializeAsync` creates schema v1 only when the
   database is empty, rejects newer versions, and has **no migration runner**. Any Phase 4 schema
   change requires a real, tested migration path.
2. **The `Tasks.state` CHECK constraint is closed** over eight states
   (`queued`, `running`, `cancel_requested`, `succeeded`, `failed`, `canceled`, `interrupted`,
   `needs_review`). Adding `awaiting_approval` requires a table rebuild in SQLite.
3. **No message/session continuity.** `CreateSubmissionAsync` creates a new session per submission
   and stores exactly one user `Messages` row. There is no session history endpoint.
4. **Agent state is a JSON checkpoint.** `AgentRunSnapshot` includes plan, plan hash, run state,
   step states and attempt records. It is stored in `Checkpoints.checkpoint_json` and mirrored into
   `TaskSteps`. There is no dedicated agent table.
5. **Recovery is deliberately non-resuming.** `RecoverAfterUncleanShutdownAsync` transitions
   nonterminal tasks to `Interrupted` with `automaticResume:false`. `TaskStateMachine` allows
   `Interrupted -> NeedsReview` only.
6. **Approval is a port, not a subsystem.** `IApprovalGate` returns `Approved`, `Denied` or
   `NotProvided`; the default is `NotProvided`. Approval requests bind task, step, capability,
   argument hash and risk, but are not persisted.
7. **IPC is protocol v1 with four operations.** Frame max 65,536 bytes; text max 16,384 UTF-8
   bytes; result max 32,768 UTF-8 bytes; client deadline max 10 seconds.
8. **The capability descriptor is minimal:** ID, version, description, risk, side-effect flag,
   verification flag, and a small argument list. There is no scope, idempotency, restart-safety,
   platform, prerequisite, deprecation or reconciliation metadata.
9. **No embeddings/FTS/memory/artifact/experience tables exist.** `docs/engineering/MEMORY_DESIGN.md`
   states the memory schema is unapproved; vector search is deferred.
10. **The provider is shared** by Phase 1 `ReasoningService` and `ModelAgentPlanner`; changing
    context or output budgets affects both paths.
11. **The database path is ACL-checked** and broad write principals fail closed. Same-user
    processes are explicitly not isolated.
12. **No proactive code exists.** `Program.cs` registers only initialization, single-instance, task
    worker and the named-pipe server.
13. **Task outcomes are thin.** A completed task stores the plan snapshot, step rows, a
    `succeeded` state and a completion message; it does not store an objective summary, decisions,
    produced-artifact identity or follow-up obligations.
14. **Artifacts are only implicit.** The sandbox capability pack returns file names/content in
    memory, but nothing indexes them as durable artifacts.

---

## 3. Current architecture and reusable components

### 3.1 Component map as implemented

| Layer | Project / file | What it owns | Reusable in Phase 4? |
|---|---|---|---|
| Contracts | `Rio.Contracts` | IPC envelopes, four operations, `IModelProvider`, JSON options | Yes; extend by versioning |
| Core | `Rio.Core` | Task state machine, repository interface, reasoning responses, credential screening | Yes; extend task state carefully |
| Persistence | `Rio.Persistence` | SQLite schema v1, task repository, agent execution store, ACL verification | Yes; add migration + stores |
| Agent | `Rio.Agent` | Plan contract, validator, scheduler, policy, approval port, orchestrator, planner | Yes; extend, do not rewrite |
| Sandbox | `Rio.Capabilities.Sandbox` | In-memory capabilities and verifiers | Yes; keep as the safe test pack |
| Provider | `Rio.Providers.Ollama` | Ollama HTTP adapter, options validation, health | Yes; add embedding capability later only if approved |
| Transport | `Rio.Transport.NamedPipes` | Framed current-user named-pipe server/client | Yes; add v2 operations |
| Runtime | `Rio.Runtime` | Generic Host, composition root, workers, request handler | Yes; add mailbox/coordinators |
| Tools | `tools/Rio.DevCli`, `Rio.ModelEval`, `Rio.AgentEval` | Diagnostics/evaluation | Extend DevCli; reuse eval patterns |

### 3.2 Data flow that must be preserved

```text
client -> IPC -> RuntimeRequestHandler -> ITaskRepository (durable task)
       -> worker (TaskWorker or AgentTaskWorker)
       -> planner (IModelProvider) -> validated AgentPlan
       -> orchestrator -> policy/approval -> adapter -> verifier
       -> durable snapshot/report -> get-task
```

Invariants to keep:

- The model never authorizes or executes.
- Every side effect has a persisted intent before invocation.
- Uncertain side effects are never retried.
- All external input and model output are untrusted until validated.
- Durable writes must not be lost merely because a caller token is canceled.
- The pipe is local-only and same-user, not a sandbox against same-user malware.

### 3.3 Existing data structures worth extending rather than replacing

- `AgentRunSnapshot` is the natural continuity record; add fields rather than a parallel state
  machine.
- `Checkpoints.checkpoint_json` already stores agent progress and survives completion/interruption.
- `AuditEvents` is the append-oriented audit trail; add typed event names, keep IDs/hashes.
- `TaskSteps` is the queryable mirror; keep it in sync.
- `IAgentExecutionStore` is the persistence port; extend it with new methods, do not leak SQLite into
  `Rio.Agent`.
- `IApprovalGate` is the correct policy boundary; replace the default implementation with a durable
  gate, not with model logic.
- `Sessions` and `Messages` already give task/conversation references; experience records should link
  to them rather than duplicate transcripts.

### 3.4 Reuse verdict

The existing runtime is a good base. Phase 4 should **add modules and ports** and **avoid rewriting**
the Phase 1/Phase 3 execution path. The unavoidable structural changes are the SQLite schema
migration and the task-state expansion needed for durable approval parking.

---

## 4. Architectural gaps

| # | Gap | Consequence today | Phase 4 response |
|---|---|---|---|
| G1 | No durable memory store | RIO forgets everything except one task row | Memory domain + SQLite store + lifecycle |
| G2 | No extraction/consolidation | Nothing becomes reusable knowledge | Candidate pipeline, scoring, dedup, conflicts, consolidation |
| G3 | No context assembly | Each task sees only its own goal | Bounded ranked context pipeline |
| G4 | No retrieval | No meaning/keyword/entity/time recall | Hybrid retrieval + optional embeddings |
| G5 | No user memory controls | Cannot inspect/correct/export/delete | IPC v2 memory operations + export |
| G6 | No durable approval | Approval-required work fails | Approval tables, lifecycle, IPC, resume |
| G7 | No automatic continuity | Restart leaves work interrupted forever | Recovery coordinator + eligibility + reconciliation |
| G8 | No proactive pipeline | No monitoring or notification | Event envelope, subscriptions, policy, inbox |
| G9 | Capability descriptor too narrow | Cannot express scopes, idempotency, restart safety | Descriptor v2 + registry policy |
| G10 | No migration framework | Any schema change risks data loss | Versioned migration runner + backup |
| G11 | No context/token budgeting | Future context growth will overflow | `IContextBudgetPolicy` + manifests |
| G12 | No memory privacy lifecycle | Risk of indefinite transcript retention | Retention classes, deletion tombstones, export |
| G13 | No approval audit reconstruction | Cannot prove who approved what | Durable approval + audit events |
| G14 | No proactive dedup/quiet hours | Notification spam risk | Deterministic policy + dedup keys |
| G15 | No experience index | Cannot recall what was done, why, or what remains | Durable task-experience records |
| G16 | No artifact index | Cannot locate or verify a file RIO produced earlier | Artifact registry with identity, hash and verification |
| G17 | No obligation/deadline model | Follow-ups and commitments are lost | Follow-up and obligation tracking tied to experiences |
| G18 | No embedding-independent recall guarantee | Recall would degrade without a model | Lexical/entity/time/experience/artifact/graph first |
| G19 | Permission model is binary per step | Routine work risks approval fatigue | Narrow pre-authorized scopes with expiry/revocation |
| G20 | No artifact existence semantics | A stored path would be treated as truth | Verification state; path is a hint, not existence |

---

## 5. Proposed Phase 4 scope and boundaries

### 5.1 Proposed in-scope deliverables

1. **Schema v2 migration framework** with backup, transactional apply, verification and fail-closed
   behavior, plus controlled rebuild of `Tasks` for `awaiting_approval`.
2. **Memory domain and store** covering semantic, episodic, project, procedural and working memory,
   with provenance, importance, confidence, validity, links, status and retention.
3. **Experience index** covering original objective, timestamps, task/session references, execution
   summary, outcomes, decisions, entities, artifacts and follow-up obligations; `task_id` identity,
   idempotent creation and non-unique objective hashes for candidate recall.
4. **Artifact registry** covering identity, filename, MIME type, canonical location, timestamps,
   producing task/request, associations, size/hash, simulated availability state, permitted extracted
   text, summary, provenance, tombstone-safe deletion and staged future verification.
5. **Deterministic automatic-retention and epistemic policy** for routine memory and artifact
   metadata, without per-item approval; explicit fact/intention/preference/claim/candidate classes,
   evidence preservation, sensitive/credential handling and update/supersession/conflict/correction
   rules.
6. **Retrieval and context assembly** using lexical, entity, temporal, experience, artifact and
   graph modes, with optional embeddings, numerical acceptance thresholds, budgets, manifests and
   trust labels; plus cross-domain deletion propagation.
7. **Task continuity and recovery** with resume eligibility, revalidation, reconciliation and safe
   non-replay.
8. **Approval and permission subsystem** with durable requests, expiring/revocable narrow scope
   grants, single-use decisions, audit and resume; routine R0/R1 work stays autonomous.
9. **Proactive foundation**: event envelope, subscriptions, contextual correlation, deterministic
   conditions, dedup, relevance, quiet hours, notification inbox and follow-up state.
10. **Capability descriptor v2** and registry policy: scopes, version/deprecation, idempotency,
    restart safety, prerequisites, reconciliation and health, introduced only where a milestone
    needs them.
11. **IPC protocol v2** additive operations for memory, experience, artifacts, approvals, monitors
    and manual resume.
12. **User controls**: inspection, correction, export, deletion, pause/disable, cancellation.
13. **Documentation, evaluation harnesses and acceptance tests.**

### 5.2 Proposed out-of-scope

- Real Windows capability adapters (filesystem beyond sandbox, process, registry, services,
  network, input simulation).
- Real proactive source adapters (email, calendar, browser, filesystem watchers, microphone).
- Autonomous external actions and self-installation.
- Production model approval, model downloads, embedding model installation without approval.
- Desktop/voice UI.
- Android/remote access.
- Cloud sync, hosted vector DB, paid services.
- Windows autostart/service configuration.
- Copying arbitrary file bytes into a RIO-managed content store (§9.6).

### 5.3 Scope decision to be made by the owner

This proposal recommends **one Phase 4 delivered as staged milestones**, not a bundle of independent
subsystems, because memory, experience, artifacts, retrieval, approvals and proactive correlation
share the same data model, policy and audit. Capability descriptor work is included only where a
milestone requires it.

**OPEN:** whether the owner prefers (a) the seven-priority sequence in §20 (recommended),
(b) memory/experience/artifacts first with proactive deferred to a later phase, or (c) a narrower
initial scope (memory + artifacts only).

---

## 6. Proposed Phase 4 component architecture

### 6.1 New and changed modules

```text
src/Rio.Memory/        provider-neutral memory domain:
                       categories, items, provenance, scoring, links,
                       dedup, conflicts, retention, retrieval interfaces
src/Rio.Experience/    durable task-history domain:
                       experience records, outcomes, decisions,
                       obligations, entity/artifact links, search
src/Rio.Artifacts/     artifact registry domain:
                       identity, location, hash, verification state,
                       extracted-text ports, summaries, associations
src/Rio.Context/       context assembly and budgeting:
                       token estimation, section budgets, ranking,
                       manifests, summarization ports
src/Rio.Approvals/     durable approval and permission domain:
                       requests, decisions, scope grants, expiry, policy binding
src/Rio.Proactive/     event envelope, subscriptions, correlation,
                       relevance, quiet hours, notification policy, follow-ups
src/Rio.Agent/         (extend) descriptor v2, scope-aware policy port,
                       restart/reconciliation metadata
src/Rio.Persistence/   SQLite stores + migration runner for the above
src/Rio.Runtime/       composition, workers, IPC v2 handlers, recovery coordinator
src/Rio.Contracts/     protocol v2 DTOs (additive)
```

### 6.2 Dependency direction

```text
Rio.Contracts  <-  Rio.Core  <-  Rio.Agent  <-  Rio.Runtime
      ^                ^             ^
      |                |             |
 Rio.Memory  ----> Rio.Context       |
      ^                             |
 Rio.Experience ------------------- |
      ^                             |
 Rio.Artifacts -------------------- |
      ^                             |
 Rio.Approvals -------------------- |
      ^                             |
 Rio.Proactive -------------------- |

Rio.Persistence implements ports from Core/Agent/Memory/Experience/Artifacts/
Approvals/Proactive.
Rio.Runtime is the only composition root that wires concrete adapters.
```

Rules:

- `Rio.Memory`, `Rio.Experience`, `Rio.Artifacts`, `Rio.Context`, `Rio.Approvals` and
  `Rio.Proactive` must not reference SQLite, HTTP, named pipes, or Ollama.
- `Rio.Agent` must not reference memory/experience/artifact/proactive modules. Integration happens
  in runtime composition and narrow ports.
- `Rio.Experience` and `Rio.Artifacts` may reference `Rio.Memory` domain types (entities, scopes)
  but not its store implementation.
- `Rio.Persistence` may implement multiple store interfaces but must not contain policy.
- `Rio.Contracts` remains transport-agnostic.

### 6.3 Why not microservices or a separate process

A separate memory/artifact service or event broker adds lifecycle, IPC, authentication, backup and
failure modes without a demonstrated need for a single-user local runtime. The existing
single-process modular host is sufficient. If a future capability needs isolation, the approved
worker boundary in D-017 remains the mechanism. **PROPOSED: stay in one process for Phase 4.**

### 6.4 Decision record — D4-01 modular single-process extension

- **Why:** least operational complexity, reuses DI/host/SQLite, preserves atomic task/memory/artifact
  transactions.
- **Alternatives:** separate memory service; embedded vector DB; message broker.
- **Advantages:** simple deployment, transactional consistency, easy testing.
- **Disadvantages:** one process crash affects all modules; no independent scaling.
- **Complexity:** S (module boundaries) to M (coordination).
- **Testing:** project-boundary tests, composition tests, no SQLite/HTTP references from domain
  projects.

---

## 7. Memory data model and storage design

### 7.1 Memory categories

| Category | Purpose | Default durability | Examples |
|---|---|---|---|
| Working | Context for the active task | Task-scoped, ephemeral | current plan, retrieved snippets, budget state |
| Episodic | What happened, bounded | Configurable retention | task completed, event occurred, conversation summary |
| Semantic | Facts and preferences | Durable after policy | "prefers concise answers", "lives in ..." |
| Project | Project context, decisions, files | Durable, scoped | "BourseX uses .NET 10" |
| Procedural | Learned reusable workflow | Durable, versioned | "how to produce the 2D style" |

Working memory is **not** a durable memory table by default. It is a bounded context snapshot
attached to the task/checkpoint and discarded at terminal completion. Durable **experience**
records (§8) are separate from bounded episodic summaries: an experience is a structured historical
record, not a chat summary.

### 7.2 Proposed record model

A memory item is an application-owned record, not a chat transcript:

```text
MemoryItem
  memoryId            stable id (GUID N)
  scopeId             user | project | task | session
  category            semantic | episodic | project | procedural
  subject             optional normalized subject
  predicate           optional normalized predicate
  objectJson          optional typed value
  content             human-readable statement (bounded)
  importance          0..100
  confidence          0..100
  sensitivity         normal | personal | sensitive
  epistemicClass      confirmed_user_fact | user_intention | user_preference |
                      verified_task_outcome | external_claim |
                      model_inferred_candidate | unknown_conflicting
  status              candidate | active | superseded | contradicted | deleted | expired
  validFromUtc        optional
  validToUtc          optional (null = open)
  createdUtc / updatedUtc
  lastAccessedUtc / accessCount
  retentionClass      ephemeral | short | standard | long | permanent
  expiresUtc          optional
  sourceKind          user_explicit | task_outcome | conversation | project_file | event | artifact
  sourceRef           task/session/message/file/artifact/event id
  sourceTrust         trusted_user | untrusted_external | model_inferred
  sourceHash          hash of the source fragment
  extractionMethod    deterministic | model_assisted | user_created
  modelRef            optional; recorded only if a model influenced extraction
  policyVersion       policy that allowed storage
  contentHash         dedup hash
  supersedesMemoryId  optional
```

### 7.3 Proposed tables (schema v2, indicative)

All tables are new and additive except the `Tasks` rebuild described in §19. Exact names/columns
are subject to review.

```sql
-- Scope registry
MemoryScopes(
  scope_id TEXT PRIMARY KEY,
  kind TEXT NOT NULL CHECK (kind IN ('user','project','task','session')),
  name TEXT NOT NULL,
  created_utc TEXT NOT NULL,
  archived_utc TEXT NULL
);

-- Durable memory items
MemoryItems(
  memory_id TEXT PRIMARY KEY,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id),
  category TEXT NOT NULL CHECK (category IN ('semantic','episodic','project','procedural')),
  subject TEXT NULL,
  predicate TEXT NULL,
  object_json TEXT NULL,
  content TEXT NOT NULL,
  importance INTEGER NOT NULL CHECK (importance BETWEEN 0 AND 100),
  confidence INTEGER NOT NULL CHECK (confidence BETWEEN 0 AND 100),
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  epistemic_class TEXT NOT NULL CHECK (epistemic_class IN
    ('confirmed_user_fact','user_intention','user_preference',
     'verified_task_outcome','external_claim','model_inferred_candidate',
     'unknown_conflicting')),
  status TEXT NOT NULL CHECK (status IN ('candidate','active','superseded','contradicted','deleted','expired')),
  valid_from_utc TEXT NULL,
  valid_to_utc TEXT NULL,
  created_utc TEXT NOT NULL,
  updated_utc TEXT NOT NULL,
  last_accessed_utc TEXT NULL,
  access_count INTEGER NOT NULL DEFAULT 0,
  retention_class TEXT NOT NULL,
  expires_utc TEXT NULL,
  source_kind TEXT NOT NULL,
  source_ref TEXT NULL,
  source_trust TEXT NOT NULL,
  source_hash TEXT NULL,
  extraction_method TEXT NOT NULL,
  model_ref TEXT NULL,
  policy_version INTEGER NOT NULL,
  content_hash TEXT NOT NULL,
  supersedes_memory_id TEXT NULL REFERENCES MemoryItems(memory_id)
);
CREATE INDEX IX_MemoryItems_Scope_Status ON MemoryItems(scope_id, status);
CREATE INDEX IX_MemoryItems_Category_Status ON MemoryItems(category, status);
CREATE INDEX IX_MemoryItems_Expires ON MemoryItems(expires_utc);
CREATE INDEX IX_MemoryItems_Subject ON MemoryItems(scope_id, subject, predicate);
CREATE UNIQUE INDEX UX_MemoryItems_Scope_ContentHash ON MemoryItems(scope_id, content_hash);

-- Multiple evidence references per item; source evidence is preserved
MemoryEvidence(
  evidence_id TEXT PRIMARY KEY,
  memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  source_kind TEXT NOT NULL,
  source_ref TEXT NOT NULL,
  source_trust TEXT NOT NULL,
  asserted_utc TEXT NULL,
  observed_utc TEXT NOT NULL,
  evidence_hash TEXT NULL,
  note TEXT NULL
);
CREATE INDEX IX_MemoryEvidence_Memory ON MemoryEvidence(memory_id);

-- Typed relationships
MemoryLinks(
  link_id TEXT PRIMARY KEY,
  from_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id),
  to_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id),
  relation TEXT NOT NULL CHECK (relation IN ('related_to','part_of','supersedes','contradicts','derived_from','mentions')),
  weight INTEGER NOT NULL DEFAULT 50,
  created_utc TEXT NOT NULL,
  provenance TEXT NOT NULL
);

-- Entities for keyword/entity retrieval
MemoryEntities(
  entity_id TEXT PRIMARY KEY,
  canonical_name TEXT NOT NULL,
  entity_type TEXT NOT NULL,
  aliases_json TEXT NOT NULL,
  created_utc TEXT NOT NULL
);
MemoryItemEntities(
  memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id),
  PRIMARY KEY (memory_id, entity_id)
);

-- Extraction/review staging
MemoryCandidates(
  candidate_id TEXT PRIMARY KEY,
  source_kind TEXT NOT NULL,
  source_ref TEXT NOT NULL,
  scope_id TEXT NOT NULL,
  proposed_category TEXT NOT NULL,
  content TEXT NOT NULL,
  extracted_json TEXT NOT NULL,
  importance INTEGER NOT NULL,
  confidence INTEGER NOT NULL,
  sensitivity TEXT NOT NULL,
  status TEXT NOT NULL CHECK (status IN ('pending','accepted','rejected','merged','expired')),
  decision_reason TEXT NULL,
  created_utc TEXT NOT NULL,
  decided_utc TEXT NULL
);

-- Contradictions and consolidation
MemoryConflicts(
  conflict_id TEXT PRIMARY KEY,
  memory_a_id TEXT NOT NULL REFERENCES MemoryItems(memory_id),
  memory_b_id TEXT NOT NULL REFERENCES MemoryItems(memory_id),
  detected_utc TEXT NOT NULL,
  status TEXT NOT NULL CHECK (status IN ('unresolved','a_wins','b_wins','merged','dismissed')),
  resolved_utc TEXT NULL,
  resolved_by TEXT NULL
);

-- Optional embeddings; model-specific, never authoritative
MemoryEmbeddings(
  memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  model_id TEXT NOT NULL,
  dimensions INTEGER NOT NULL,
  vector BLOB NOT NULL,
  norm REAL NOT NULL,
  created_utc TEXT NOT NULL,
  PRIMARY KEY (memory_id, model_id)
);

-- Context audit: IDs/hashes/sizes, not duplicated content
ContextManifests(
  manifest_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL,
  request_id TEXT NOT NULL,
  budget_json TEXT NOT NULL,
  sections_json TEXT NOT NULL,
  created_utc TEXT NOT NULL
);
```

### 7.4 Keyword search

**PROPOSED:** use SQLite FTS5 if the bundled SQLite build supports it; otherwise fall back to a
normalized keyword table with `LIKE`/token matching. The implementation must verify FTS5 support at
startup and record the result. FTS5 tokenization is not a substitute for semantic retrieval and must
never be the only recall path for long-term memory. Experience and artifact text may share a FTS
index or use separate virtual tables; either is acceptable if the public interfaces stay stable.

### 7.5 Embeddings and vector storage

**PROPOSED:** keep embedding storage optional and provider-neutral:

```text
IEmbeddingProvider
  string ModelId { get; }
  int Dimensions { get; }
  Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken ct);
```

- Store vectors as `BLOB` with model ID, dimensions and norm.
- Search by cosine over a **filtered, bounded candidate set**, not a full unbounded scan on every
  request.
- If no embedding provider is configured, use keyword/entity/time/experience/artifact retrieval and
  mark semantic retrieval degraded.
- Do not add a vector database dependency. For the expected single-user scale, an in-process scan
  over a bounded candidate set is sufficient; revisit only with measured need.
- Embeddings are derived data: deleting a memory deletes its vectors.

**OPEN:** whether an embedding model may be installed/used under the zero-cost and hardware
constraints. This proposal does not authorize any model download.

### 7.6 Storage, encryption and backup

- **Storage:** one local SQLite database in the existing ACL-protected per-user directory.
- **Encryption:** **OPEN.** The existing database is not encrypted. Phase 4 should not claim
  encryption. Options are (a) rely on OS ACL + disk encryption, (b) add an approved encrypted
  SQLite build, (c) add field-level protection for sensitive memory. Any option that adds a package
  requires approval.
- **Backup:** propose a pre-migration backup using the SQLite backup API and a documented manual
  restore procedure. No cloud backup.
- **Sensitive data:** credentials remain excluded; memory is not a credential store.

### 7.7 Deletion and export semantics

- **Delete:** remove content/search indexes/embeddings/links; write a non-content tombstone audit
  event (`memory.deleted`, ID/hash/reason only). Dependent summaries must be marked stale or
  regenerated. Cross-domain propagation is defined in §16.5.
- **Export:** user-initiated, bounded, to an owner-approved path; include provenance and timestamps;
  exclude secrets and internal-only audit fields. Export must be audited.
- **Correction:** edits create a new version (or set `supersedesMemoryId`) rather than silently
  rewriting history; the user-visible item is the active version.

### 7.8 Decision record — D4-02 SQLite memory store with optional embeddings

- **Why:** reuse existing transactional local storage; avoid new infrastructure; support provenance
  and user control.
- **Alternatives:** JSON files (weak query/transactions), PostgreSQL (extra service), hosted vector
  DB (cost/privacy), dedicated embedded vector DB (new dependency).
- **Advantages:** one file, transactional, ACL-checked, easy backup, FTS available.
- **Disadvantages:** no native vector index; manual migration; single-writer contention.
- **Complexity:** M for schema/store, M–L for hybrid retrieval.
- **Testing:** migration tests, CRUD, provenance, dedup, deletion cascade, FTS fallback, vector
  scan correctness, 10k/100k-item performance.

---

## 8. Durable experience memory (task history)

### 8.1 Why a separate experience index

Bounded episodic summaries lose exactly the information the owner needs months later: what was
asked, what RIO did, which files were produced, which decisions were made, and what was left
outstanding. Semantic facts alone cannot reconstruct a past task. The experience index is therefore
a **first-class durable domain**, not a derived summary.

An experience record is created when a task reaches a terminal state (or a meaningful partial state)
and is updated when linked artifacts or obligations change. It is **not** a second copy of the
transcript; it stores bounded, structured, provenance-linked fields.

### 8.2 Proposed experience record

```text
TaskExperience
  experienceId          stable id
  taskId / sessionId    stable references (unique per task)
  objective             original user objective, bounded and sanitized
  objectiveHash         dedup/normalization hash
  createdUtc / startedUtc / completedUtc
  outcome               succeeded | failed | canceled | interrupted | partial
  executionSummary      bounded, human-readable what-happened summary
  outcomeSummary        bounded result statement
  decisionSummary       bounded list of choices made and why
  followUpJson          bounded obligations: text, dueUtc, status, owner
  importance            0..100
  sensitivity           normal | personal | sensitive
  retentionClass        short | standard | long | permanent
  status                active | archived | redacted | deleted
  sourceTrust           trusted_user | system | model_inferred
  policyVersion
  lastVerifiedUtc
  contentHash
```

Related records:

```text
ExperienceEntities(experience_id, entity_id, role)
ExperienceArtifacts(experience_id, artifact_id, role)   -- produced | referenced | modified
ExperienceDecisions(experience_id, decision_id, summary, madeUtc)
ExperienceFollowUps(experience_id, follow_up_id, text, due_utc, state, created_utc)
```

`ExperienceDecisions` captures product/task decisions that matter later (for example, "chose SQLite
over a document store"), not low-level step logs. Step-level detail remains in `TaskSteps` and the
checkpoint.

### 8.3 Proposed tables

```sql
TaskExperiences(
  experience_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL UNIQUE,
  session_id TEXT NULL,
  objective TEXT NOT NULL,
  objective_hash TEXT NOT NULL,
  created_utc TEXT NOT NULL,
  started_utc TEXT NULL,
  completed_utc TEXT NULL,
  outcome TEXT NOT NULL CHECK (outcome IN ('succeeded','failed','canceled','interrupted','partial')),
  execution_summary TEXT NOT NULL,
  outcome_summary TEXT NULL,
  decision_summary TEXT NULL,
  importance INTEGER NOT NULL CHECK (importance BETWEEN 0 AND 100),
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  retention_class TEXT NOT NULL,
  status TEXT NOT NULL CHECK (status IN ('active','archived','redacted','deleted')),
  source_trust TEXT NOT NULL,
  policy_version INTEGER NOT NULL,
  last_verified_utc TEXT NULL,
  content_hash TEXT NOT NULL
);
CREATE INDEX IX_TaskExperiences_Created ON TaskExperiences(created_utc);
CREATE INDEX IX_TaskExperiences_Outcome ON TaskExperiences(outcome, created_utc);
-- Non-unique: identical objectives across independent tasks are expected and valid.
CREATE INDEX IX_TaskExperiences_ObjectiveHash ON TaskExperiences(objective_hash);

ExperienceEntities(
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id),
  role TEXT NOT NULL,
  PRIMARY KEY (experience_id, entity_id, role)
);

ExperienceArtifacts(
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE RESTRICT,
  role TEXT NOT NULL CHECK (role IN ('produced','referenced','modified')),
  PRIMARY KEY (experience_id, artifact_id, role)
);

ExperienceDecisions(
  decision_id TEXT PRIMARY KEY,
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  summary TEXT NOT NULL,
  made_utc TEXT NOT NULL
);

ExperienceFollowUps(
  follow_up_id TEXT PRIMARY KEY,
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  text TEXT NOT NULL,
  due_utc TEXT NULL,
  state TEXT NOT NULL CHECK (state IN ('open','suggested','accepted','dismissed','completed','expired')),
  created_utc TEXT NOT NULL,
  updated_utc TEXT NOT NULL
);
```

### 8.3.1 Experience identity and idempotent creation (revision 2.1; audit corrected in 2.2)

The unique identity of one experience is **`task_id`**, not the objective. Revision 2's proposed
`UNIQUE(objective_hash)` was incorrect and is removed.

Rules:

- `task_id` is unique (one durable experience per task) and is the only uniqueness constraint that
  represents identity.
- Multiple independent tasks may have identical objectives and identical `objective_hash` values.
  Each keeps its own `experience_id`, timestamps, outcome, artifacts and follow-ups, and each must
  remain independently retrievable.
- `objective_hash` is a **non-unique retrieval and deduplication-suggestion key only**. It may be
  used to find "similar earlier tasks", but it must never merge, overwrite or suppress a distinct
  experience.
- Creation is **idempotent for the same `task_id`**, including retries, duplicate worker delivery and
  crash recovery: a second attempt must return the existing record rather than insert a new one.
  Implement as a single transaction using `INSERT ... ON CONFLICT(task_id) DO NOTHING` followed by a
  read, or an upsert limited to mutable derived fields.
- **The logical `experience.created` audit event is exactly one per task** (revision 2.2 correction).
  Attempt IDs are not a safe deduplication key because a retry may carry a new attempt ID. Use a
  deterministic event identity derived from `(task_id, 'experience.created')` (for example a stable
  hash or the experience ID), or a unique constraint on `(task_id, event_type)` for creation events.
  Repeating creation with a different attempt ID must not create a second `experience.created` event.
- Retry diagnostics are separate event types (for example `experience.creation_attempt` or
  `experience.creation_retry`) keyed by the attempt ID. They may legitimately be multiple and are
  never counted as creation events.
- Identity-mismatch auditing is preserved: `experience.identity_mismatch` is its own event type, may
  occur more than once with different observed hashes, and is never suppressed by the creation-event
  uniqueness rule.
- If an existing row for the task has a different objective hash (for example because the task's
  objective was edited or normalized differently), do not overwrite silently: record a
  `experience.identity_mismatch` audit event and keep the original objective unless an explicit
  correction is applied.
- A deduplication suggestion ("this looks like an earlier task") is advisory UI/retrieval metadata;
  it is never stored as a merge and never deletes history.

Revision 2.1 also removes any implication that repeated objectives are "the same experience". The
newest matching experience may be shown first, but all matches remain separate rows.

### 8.4 What is indexed and what is not

Indexed: objective, bounded execution/outcome/decision summaries, outcome class, timestamps,
task/session references, project scope, entities, produced/referenced artifacts and follow-ups.

Not indexed by default: full prompts, full model output, raw tool payloads, secrets, or complete
conversation transcripts. Raw step records remain in the existing task tables under their own
retention; experience records reference them.

### 8.5 Retention policy

**PROPOSED** defaults (owner may change):

| Data | Retention | Deletion behavior |
|---|---|---|
| Experience record (objective, outcome, summaries) | **long-term — until user deletion**; no universal expiry | Tombstone + remove search text |
| Decision summaries | long-term — same as experience | same as experience |
| Follow-up obligations | short — until completed/dismissed + a bounded grace period (proposed 1 year) | archive, then delete |
| Transient working data | ephemeral — task end | discard; never durable |
| Artifact metadata and location history | until artifact is deleted (independent of experience deletion) | tombstone with hash only |
| Raw task step rows/checkpoints | existing task retention (unchanged) | unchanged |
| Full conversation messages | existing retention (unchanged) | unchanged |

Rationale: historical recall must survive far longer than conversational detail. **Revision 2.2
removes the proposed 5-year universal expiry**: useful experience metadata is retained by default
until the user deletes it, and retention is governed by explicit policy, privacy controls and
retention classes rather than one fixed period. Short-lived obligations and transient working data
keep shorter retention. A retention job must be bounded, cancellable, audited and idempotent, and
must never leave search indexes pointing at deleted rows.

### 8.6 Special cases

- **Failed/canceled tasks**: record an experience with the failure class and summary; do not store
  sensitive error payloads verbatim.
- **Partial tasks**: record outcome `partial` with the last verified step and open follow-ups.
- **Repeated objectives**: identical objectives are valid and independently retrievable; the
  objective hash supports "I asked you this before" candidate retrieval and a deduplication
  *suggestion*, never a storage merge. Each task keeps its own experience and outcome.
- **User correction**: corrections create a new experience version or update the summary with an
  audit event; the original objective is not silently rewritten.

### 8.7 Decision record — D4-03 durable experience index

- **Why:** semantic memory and bounded episodes cannot reconstruct past work, producing artifacts,
  decisions or obligations.
- **Alternatives:** rely on `Tasks` rows (no summary/outcome/artifact semantics), transcript search
  (privacy/size), episodic summaries only (lossy at the timescale required).
- **Advantages:** direct historical recall, artifact linkage, obligation tracking, auditable.
- **Disadvantages:** additional write path per task; summary quality matters; needs retention policy.
- **Complexity:** M.
- **Testing:** creation on every terminal outcome, objective-hash candidate recall (non-unique),
  repeated identical objectives remain distinct, duplicate creation attempts for the same task are
  idempotent across retries **with different attempt IDs** and simulated crash recovery, exactly one
  `experience.created` audit event per task while retry diagnostics may be multiple,
  identity-mismatch events preserved, entity/artifact links, retention, redaction/deletion,
  correction, no transcript duplication.

---

## 9. First-class artifact registry

### 9.1 Purpose and acceptance example

The owner's acceptance example is the design target:

> A user asks RIO to create a PDF. Seven days or months later, the user describes the PDF vaguely.
> RIO must retrieve the original task, identify the artifact, verify its availability and provide its
> location.

This requires durable artifact identity independent of the task row and independent of the file's
current path. The registry must answer: what was it, who asked for it, when, where was it, does it
still exist, has it changed, and what is it about.

### 9.2 Artifact kinds and provenance

| Kind | Example | Bytes owned by RIO? |
|---|---|---|
| `created` | PDF/report generated by a capability | No in Phase 4; written by a future adapter |
| `downloaded` | file fetched from an approved source | No |
| `modified` | existing file changed by a capability | No |
| `referenced` | file the user pointed RIO to | No |

Phase 4 registers metadata only. It does not implement a real filesystem capability, does not copy
bytes, and does not read arbitrary paths.

### 9.3 Proposed artifact record and tables

```text
Artifact
  artifactId           stable id
  displayName          user-facing name
  originalFilename     as observed at creation
  mimeType             declared/detected
  canonicalUri         canonical path or approved URI
  uriKind              path | uri | virtual
  sizeBytes
  contentHash          hash of bytes at last verification
  hashAlgorithm        sha256
  createdUtc / modifiedUtc
  producingTaskId      nullable for referenced files
  producingExperienceId
  originalRequestRef   objective/message reference
  scopeId / projectId
  provenance           created | downloaded | modified | referenced
  sensitivity          normal | personal | sensitive
  retentionClass
  status               active | missing | moved | modified_externally | deleted | redacted
  existenceState       present | missing | unverified
  lastVerifiedUtc
  verificationMethod   stat | hash | user_confirmed | none
  verificationStage    simulated | real
  summary              bounded human-readable description
  extractedTextState   none | pending | available | failed | not_permitted
  sourceTrust
```

```sql
Artifacts(
  artifact_id TEXT PRIMARY KEY,
  display_name TEXT NOT NULL,
  original_filename TEXT NOT NULL,
  mime_type TEXT NOT NULL,
  canonical_uri TEXT NOT NULL,
  uri_kind TEXT NOT NULL CHECK (uri_kind IN ('path','uri','virtual')),
  size_bytes INTEGER NULL,
  content_hash TEXT NULL,
  hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
  created_utc TEXT NOT NULL,
  modified_utc TEXT NULL,
  producing_task_id TEXT NULL,
  producing_experience_id TEXT NULL,
  original_request_ref TEXT NULL,
  scope_id TEXT NOT NULL,
  project_id TEXT NULL,
  provenance TEXT NOT NULL CHECK (provenance IN ('created','downloaded','modified','referenced')),
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  retention_class TEXT NOT NULL,
  status TEXT NOT NULL CHECK (status IN ('active','missing','moved','modified_externally','deleted','redacted')),
  existence_state TEXT NOT NULL CHECK (existence_state IN ('present','missing','unverified')),
  last_verified_utc TEXT NULL,
  verification_method TEXT NOT NULL CHECK (verification_method IN ('stat','hash','user_confirmed','none')),
  verification_stage TEXT NOT NULL CHECK (verification_stage IN ('simulated','real')),
  summary TEXT NULL,
  extracted_text_state TEXT NOT NULL CHECK (extracted_text_state IN ('none','pending','available','failed','not_permitted')),
  source_trust TEXT NOT NULL
);
CREATE INDEX IX_Artifacts_Scope ON Artifacts(scope_id, status);
CREATE INDEX IX_Artifacts_ProducingTask ON Artifacts(producing_task_id);
CREATE INDEX IX_Artifacts_Hash ON Artifacts(content_hash);
CREATE INDEX IX_Artifacts_Name ON Artifacts(original_filename);

ArtifactLocations(
  location_id TEXT PRIMARY KEY,
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  uri TEXT NOT NULL,
  is_primary INTEGER NOT NULL DEFAULT 0,
  observed_utc TEXT NOT NULL,
  existence_state TEXT NOT NULL,
  content_hash TEXT NULL
);

ArtifactEntities(
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id),
  role TEXT NOT NULL,
  PRIMARY KEY (artifact_id, entity_id, role)
);

ArtifactText(
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  extractor_id TEXT NOT NULL,
  text TEXT NOT NULL,
  text_hash TEXT NOT NULL,
  created_utc TEXT NOT NULL,
  PRIMARY KEY (artifact_id, extractor_id)
);
```

### 9.4 Separating metadata, text, summary and bytes

The registry must keep four concepts distinct:

1. **Metadata** — identity, names, dates, size, hash, provenance, associations. Durable and small.
2. **Extracted text** — derived, optional, permission-dependent, may be large; stored separately and
   deletable without losing identity.
3. **Summary** — model- or policy-generated description; regenerable, marked as derived.
4. **Bytes** — owned by the source location, not by RIO in Phase 4.

Rules:

- A path is a **hint**, never proof of existence. `existence_state` is authoritative for availability.
- `contentHash` identifies bytes; if the file changes, the hash no longer matches and status becomes
  `modified_externally` until reverified.
- Artifact IDs are stable across moves and renames.
- Soft deletion is the default: identity, hash and tombstone survive; content-bearing fields are
  cleared.
- Extracted text and summaries can be deleted independently without touching identity or the file.

### 9.4.1 Deletion semantics (revision 2.1 correction)

Revision 2 conflated several different events under status `deleted`. Revision 2.1 separates them:

| Event | What changes | What survives | Physical file |
|---|---|---|---|
| **File deleted externally** | `existence_state=missing`; `status=missing`; location marked missing; `last_verified_utc` set | Artifact identity, filename, hash, task/experience links, history | Already gone; RIO does nothing |
| **Artifact metadata redacted by user** | `status=redacted`; `display_name`/`summary`/location text redacted; sensitive fields cleared; tombstone written | Artifact ID, scope, hash tombstone, deletion audit | Untouched |
| **Artifact permanently deleted from RIO** | Soft delete, then hard purge after retention/confirmation; row removed; links detached | `ArtifactTombstones` row (ID, hash, scope, reason, timestamps) and audit | **Untouched** |
| **Extracted text deleted independently** | `ArtifactText` rows removed; `extracted_text_state=none` | Artifact record, summary, locations, links | Untouched |
| **Historical experience deleted** | Experience + its decisions/follow-ups/link rows removed (cascade scoped to the experience) | Independently retained artifacts and their metadata | Untouched |
| **Physical file deletion by a future capability** | Separate approved capability action; records a deletion tombstone and audit | Artifact metadata/tombstone unless separately deleted | Deleted by the capability |

Hard rules:

1. **External file deletion never erases historical artifact metadata.** `missing` is a state, not a
   deletion.
2. **Artifact deletion never deletes a physical file.** Physical deletion is a separate capability
   action, never part of metadata cleanup, and is **DEFERRED** beyond Phase 4.
3. **Experience deletion never cascades to artifacts.** `ExperienceArtifacts` cascades only when the
   *experience* is deleted; `Artifacts` is a separate aggregate. An artifact referenced by several
   experiences remains after any one experience is removed.
4. **Tombstones survive purges.** `ArtifactTombstones` has no foreign key to `Artifacts`, so purging
   an artifact cannot remove it. Tombstones contain no filename, path, summary or extracted text.
5. **No dangling foreign keys.** `ExperienceArtifacts.artifact_id` uses `ON DELETE RESTRICT`
   (hard purge is blocked while a link exists) or is detached explicitly before purge; every purge
   path is tested with `PRAGMA foreign_key_check`.
6. **Derived data is invalidated or deleted**: extracted text, summaries, FTS rows, embeddings,
   context-manifest references and cached retrieval results. Stale summaries are marked
   `derived_stale` and regenerated only from still-retained sources.

### 9.4.2 Tombstone model and transaction/audit ordering

```sql
ArtifactTombstones(
  tombstone_id TEXT PRIMARY KEY,
  operation_id TEXT NOT NULL,           -- stable idempotency key for one deletion operation
  artifact_id TEXT NOT NULL,            -- deliberately no FK to Artifacts
  scope_id TEXT NOT NULL,
  content_hash TEXT NULL,
  hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
  deletion_kind TEXT NOT NULL CHECK (deletion_kind IN
    ('metadata_redacted','metadata_deleted','text_deleted','physical_delete')),
  reason_code TEXT NOT NULL,
  deleted_by TEXT NOT NULL,
  deleted_utc TEXT NOT NULL,
  physical_file_action TEXT NOT NULL CHECK (physical_file_action IN ('none','requested','completed')),
  source_task_id TEXT NULL,
  detail_json TEXT NULL                -- redacted metadata only; never content
);
-- Retry idempotency: one tombstone per logical operation...
CREATE UNIQUE INDEX UX_ArtifactTombstones_Operation ON ArtifactTombstones(operation_id);
-- ...but the same artifact/kind may legitimately occur many times over its lifetime
-- (for example extract -> delete -> recreate -> delete). Do NOT make (artifact_id, deletion_kind) unique.
CREATE INDEX IX_ArtifactTombstones_Artifact ON ArtifactTombstones(artifact_id, deleted_utc);
```

Tombstone identity rules (revision 2.2 correction):

- `operation_id` is a stable, caller- or system-assigned idempotency key for **one** deletion
  operation. A retried request reuses it; a repeated operation returns the existing tombstone.
- Multiple tombstones may exist for the same `(artifact_id, deletion_kind)` when they represent
  separate legitimate operations over time. Historical tombstones are not overwritten.
- Repeated extracted-text deletion after re-extraction creates a new tombstone (new operation ID),
  not an update of the old one.
- Tombstones still have no FK to `Artifacts`, so hard purge cannot remove them.
- A tombstone is never deleted by retention cleanup while its audit/legal retention applies.

Deletion transaction and audit ordering (every deletion path):

1. Authorize the request and resolve scope; reject cross-scope or unauthorized deletion.
2. Begin one SQLite transaction.
3. Write the append-only audit event `artifact.deletion_started` with IDs/hashes and reason; never
   content.
4. Update `Artifacts` status and redact/clear content-bearing fields (or delete on hard purge).
5. Delete or invalidate derived rows: `ArtifactText`, FTS entries, embeddings, summary stubs,
   and context/cache references.
6. Detach or restrict-cascade links (`ExperienceArtifacts`, `ArtifactEntities`, `ArtifactLocations`)
   according to the event; insert the tombstone with its stable `operation_id` (idempotent on retry).
7. Run `PRAGMA foreign_key_check` for affected tables.
8. Commit.
9. Write `artifact.deletion_completed` with the tombstone ID (post-commit; if it fails, the tombstone
   is the durable record and the event is retried idempotently).

Rules: tombstone creation and status change are atomic with the transaction. Asynchronous cleanup
(search index rebuild, context-cache eviction) runs only after commit and is idempotent; it must
never delete a tombstone. A crash before commit leaves the artifact unchanged; a crash after commit
leaves a tombstone and a retryable audit event.

### 9.5 Safe handling of moved, renamed, deleted or modified files

| Condition | Detection | Action |
|---|---|---|
| File moved/renamed | Primary path missing; same hash found under an approved root (future adapter) | Add `ArtifactLocations` entry, mark `moved`, keep ID |
| File deleted | Path missing on simulation/probe | `existence_state=missing`, `status=missing`; **metadata retained** (not a deletion) |
| File modified externally | Hash differs at verification | `status=modified_externally`, record new hash/time, keep old hash history |
| File replaced by different type | MIME/size/hash differ | Same as modified; require user confirmation before treating as the same artifact |
| Unreachable location | Timeout/denied | `unverified`, do not guess |
| Content appears elsewhere | Hash match | Candidate relocation only; require policy/user confirmation before repair |

Verification is **on demand and bounded** in Phase 4: on retrieval, on explicit user request, or on a
low-frequency scheduled check with a strict per-run cap. No background full-disk scanning.

### 9.6 Verification stages: simulated Phase 4 vs future real filesystem

Revision 2 implied that Phase 4 could "verify availability". Revision 2.1 makes the staging
explicit.

**Phase 4 (required): simulated verification only.**

- A `SimulatedArtifactLocator` implements `IArtifactLocator` against in-memory fixtures and test
  doubles. It exercises metadata, probe responses and every availability transition without touching
  the real filesystem.
- Phase 4 tests prove: `present -> missing`, `missing -> present` (restored), `present -> moved`,
  `present -> modified_externally`, `unverified -> present/missing`, timeout/denied handling, and
  the corresponding `existence_state`/`status`/`last_verified_utc` changes.
- Phase 4 **must not claim actual Windows file-existence verification**. Reports and docs say
  "simulated" wherever a probe result is shown.
- Verification results record `verification_stage = simulated` so historical data is never mistaken
  for real evidence.

**Future (not Phase 4): real locator adapter.**

- A reviewed adapter must require explicitly approved roots (no broad home-directory or drive-wide
  grants), safe path canonicalization, traversal and reparse-point protection, device/UNC rejection
  unless approved, bounded time/size/concurrency limits, and no elevation.
- Real verification is opt-in, disabled by default and separate from metadata registration.
- A real probe may stat and hash within the approved scope only; it never returns file bytes to the
  domain and never scans outside approved roots.
- Real adapters require separate owner approval and a separate capability review.

```text
IArtifactLocator
  VerificationStage Stage { get; }              // simulated | real
  Task<ArtifactProbe> ProbeAsync(ArtifactLocation location, CancellationToken ct);
  Task<IReadOnlyList<ArtifactLocation>> FindByHashAsync(string hash, ScopeRef scope, CancellationToken ct);

IDocumentExtractor
  string ExtractorId { get; }
  IReadOnlySet<string> SupportedMimeTypes { get; }
  Task<ExtractedDocument> ExtractAsync(ArtifactLocation location, CancellationToken ct);
```

- Extraction is permission-gated by scope, MIME allowlist, size limit and sensitivity policy.
- Extracted text is stored only if policy permits; otherwise `extracted_text_state=not_permitted`.
- Phase 4 uses an extraction test double only; no document parser package is added.

### 9.7 Artifact retrieval behavior

- Search by name, extension, summary, extracted text, project, entity, task, date range and hash.
- A vague reference ("the PDF about the budget") is resolved by combining:
  recent/related experience, entity/project match, artifact summary/text match, and temporal
  proximity.
- If multiple candidates match, return a ranked shortlist with task, date, size and location, and
  state uncertainty explicitly.
- Always report `existence_state`; never say "here is the file" when it is missing or unverified.

### 9.8 Decision record — D4-04 metadata-first artifact registry

- **Why:** historical artifact recall is mandatory; storing bytes or trusting paths is unsafe and
  out of scope.
- **Alternatives:** store bytes in SQLite (bloat/backup/privacy), rely on task rows (no identity or
  verification), filesystem scan on demand only (slow, no history).
- **Advantages:** durable identity, safe existence semantics, small storage, future-extensible.
- **Disadvantages:** availability depends on external state; verification cost; extraction deferred.
- **Complexity:** M.
- **Testing:** simulated locator only; create/reference/modify/move/delete/missing transitions, hash
  mismatch, duplicate names, vague-reference ranking, existence reporting, independent text
  deletion, **extract -> delete -> recreate -> delete producing multiple historical tombstones**,
  retry with the same operation ID producing one tombstone, metadata redaction, permanent metadata
  deletion, experience-deletion non-cascade, tombstone survival, `PRAGMA foreign_key_check`,
  derived-index invalidation, audit ordering.

---

## 10. Automatic memory behaviour and policy

### 10.1 Principle

Routine memory must be **automatic**; approval fatigue is a design failure. The application applies
deterministic rules, records why an item was stored, and lets the user inspect/correct/delete. A
model may propose candidates but never decides retention or authorization.

### 10.2 Epistemic classification and evidence (revision 2.1 correction)

Every durable memory item carries an explicit epistemic class. The class is application-assigned and
is not a model opinion. It prevents intentions, guesses and external claims from being presented as
confirmed facts.

| Class | Meaning | May be asserted as fact? | Typical source |
|---|---|---|---|
| `confirmed_user_fact` | User explicitly stated a present/stable fact | Yes | Explicit user statement |
| `user_intention` | Plan, possibility, hope or future intent | **No** | "I might learn Rust next year" |
| `user_preference` | Stated or repeatedly evidenced preference | Yes, as a preference | "I prefer concise answers" |
| `verified_task_outcome` | Outcome verified by application/capability | Yes, scoped to the task | Verified step/result |
| `external_claim` | Claim from a document, web page or event | **No** (attributed claim only) | External content |
| `model_inferred_candidate` | Model-generated candidate | **No** until promoted | Extraction model |
| `unknown_conflicting` | Evidence conflicts or is insufficient | **No**; surface uncertainty | Conflict detection |

Mandatory rules:

1. **Intention is not fact.** "I might learn Rust next year" is stored as `user_intention` with a
   future/conditional validity window and language preserved. It must never become "User is learning
   Rust" or "User knows Rust". Only an explicit present-tense statement can create
   `confirmed_user_fact`.
2. **Repetition of model guesses never promotes itself.** Repeating a `model_inferred_candidate`
   raises salience/confidence only within its class ceiling. Promotion requires at least one
   independent source: explicit user confirmation, a verified task outcome, or a trusted application
   source. The promotion and its evidence are audited.
3. **External claims remain attributed.** A retrieved page saying "the user's birthday is X" is an
   `external_claim`, not a user fact.
4. **Verified means application-verified.** A model saying "the task succeeded" is not verification.
5. **Evidence is preserved.** Each item stores `MemoryEvidence` rows (source kind, reference, trust,
   asserted/observed timestamps, hash). Confidence and trust are stored separately; neither is
   implied by the class.
6. **Unknown stays unknown.** If evidence is insufficient or contradictory, the item is
   `unknown_conflicting`; retrieval must show uncertainty rather than choose silently.

Class-specific confidence ceilings (PROPOSED):

| Class | Max confidence without promotion | Promotion path |
|---|---|---|
| `confirmed_user_fact` | 100 | Already confirmed; edits create a new version |
| `user_preference` | 100 (as preference) | Explicit statement or repeated behavior + confirmation |
| `user_intention` | 90 | Only a new explicit statement can convert to fact |
| `verified_task_outcome` | 100 (task-scoped) | Application verification record |
| `external_claim` | 60 | Trusted source + independent corroboration + user confirmation |
| `model_inferred_candidate` | 50 | User confirmation or verified independent evidence |
| `unknown_conflicting` | 40 | Resolve conflict with evidence; never auto-assert |

Update/supersession by class:

- A lower class never silently supersedes a higher class. A model candidate cannot overwrite a
  confirmed user fact; it creates a conflict/review entry.
- A newer `confirmed_user_fact` supersedes an older one with the same subject/predicate, preserving
  both and their evidence.
- A changed intention supersedes the previous intention, not a fact.
- Contradiction between two confirmed facts remains `unknown_conflicting` until the user resolves it;
  retrieval surfaces both with timestamps and evidence.

### 10.3 Deterministic decision inputs

- Source kind and trust: explicit user statement, verified task outcome, approved project source,
  external content, model inference.
- Epistemic class and its promotion requirements.
- Category and scope.
- Sensitivity classification.
- Confidence and importance thresholds from policy.
- Duplicate/conflict state.
- Retention class.

### 10.4 Proposed automatic-retention matrix

| Category | Default action | Approval | Notes |
|---|---|---|---|
| Stable preference (explicit user) | **Auto-store active** | None | e.g. "prefers concise answers"; high confidence |
| Stable preference (inferred) | Store as candidate, promote on repetition | None | Needs repeated evidence or user confirmation |
| User goals / evolving facts | **Auto-store with validity** | None | New value supersedes old; intentions stored as `user_intention`, not fact |
| User intentions / possibilities | **Auto-store as intention** | None | Future/conditional; never asserted as present fact |
| Project decisions | **Auto-store** | None | Link to project scope and experience |
| Important events | **Auto-store episodic** | None | Bounded summary; retention class applies |
| Task outcomes | **Auto-store experience** | None | Structured record, not a transcript |
| Artifact records | **Auto-store metadata** | None | Availability simulated separately in Phase 4 |
| Temporary information | **Working memory only** | None | Not durable by default; expires at task end |
| Sensitive personal data | **Restricted store** | Policy-gated; may require review | Higher protection, narrower retrieval |
| Credentials/secrets | **Never stored** | N/A | Screen and drop; audit a redacted event only |
| External untrusted content | Candidate only, low trust | None to store candidate | Never auto-promoted to trusted fact |
| Model-inferred facts | Candidate only, `model_inferred_candidate` | None unless sensitive | Repetition never self-promotes; needs independent evidence |

Sensitive categories that **always** require explicit user action before durable storage (proposed):
health, financial account details, government identifiers, precise location history, private
communications content, biometric data. This list is **OPEN** for owner/security review.

### 10.5 Credentials and secrets

- Reuse the existing credential-like input screening.
- Detect common secret shapes (keys, tokens, passwords, connection strings, private-key blocks) and
  refuse durable storage; do not echo the value in logs or audit.
- If a user explicitly asks to remember a secret, refuse and explain that RIO does not store
  credentials; offer a future dedicated credential store as a separate approved feature.
- Memory is never a credential store, and retrieval must never surface a secret-shaped string.

### 10.6 Scoring and explainability

Deterministic features (with an optional clamped model suggestion recorded separately):

| Feature | Importance | Confidence |
|---|---|---|
| Explicit user statement | High | High |
| Verified task outcome | Medium | High |
| Repeated across sessions | Medium | Medium |
| Project-scoped decision | High | Medium–High |
| External/untrusted source | Low | Low |
| Sensitive category | Policy-gated | Unchanged |
| Contradiction detected | Unchanged | Lower |
| Stale/expired source | Low | Lower |
| Recency | Medium | Unchanged |

Store score reasons as bounded JSON so the user can see why an item exists.

### 10.7 Update, supersession, conflict and correction

- **Update:** same scope + subject + predicate creates a new active version, sets `valid_to_utc` on
  the old one and links `supersedes`.
- **Supersession:** a newer item may supersede an older item only at an equal or higher epistemic
  class. A `model_inferred_candidate` never supersedes a `confirmed_user_fact`; it creates a review
  or conflict entry instead.
- **Conflict:** two active trusted items with the same subject/predicate and overlapping validity
  create a `MemoryConflicts` row and set `unknown_conflicting` where the application cannot decide.
  Do not silently pick one at storage time.
- **Retrieval conflict:** surface both values with provenance, epistemic class and timestamps, or ask
  the user when the task depends on the value. Never assert a single value as certain.
- **Correction:** a user edit creates a corrected `confirmed_user_fact`/
  `user_preference` version with `sourceKind=user_explicit`, `extractionMethod=user_created`, and an
  audit event. Corrections override inference and lower-class items.
- **Intention expiry:** intentions become `expired` or stale after their validity window; they are
  never converted into facts by the passage of time.
- **Deletion:** removes content and indexes; dependent summaries are marked stale (see §16.5).

### 10.8 Extraction and consolidation lifecycle

```text
experience (task result, explicit user statement, project source, event)
  -> candidate generation
  -> secret/credential screening + size/Unicode validation
  -> category + scope classification
  -> epistemic classification (fact | intention | preference | outcome | external | candidate)
  -> promotion check (independent evidence required; never repetition alone)
  -> deterministic policy decision (auto-store | candidate | reject)
  -> dedup / contradiction detection
  -> store active item (or candidate)
  -> link entities, artifacts and experiences
  -> periodic consolidation
  -> retention/expiry/deletion
```

Triggers: explicit user instruction; task completion (experience + bounded candidates); approved
project context; event occurrence if subscription allows memory capture. Conversation turns are not
promoted wholesale.

Consolidation: batch summaries of related active items, with `derived_from` links; deterministic
template fallback when no model is available; idempotent per cluster version; summaries never replace
source records unless retention allows.

### 10.9 Decision record — D4-05 policy-decided automatic retention

- **Why:** the owner requires automatic useful retention without per-item approval; unrestricted
  model-driven retention is unsafe and noisy.
- **Alternatives:** approve every item (fatigue); store everything (privacy/storage); never store
  (no memory).
- **Advantages:** low friction, explainable, auditable, user-correctable, works offline.
- **Disadvantages:** heuristic quality; sensitive-category policy needs care.
- **Complexity:** M.
- **Testing:** matrix-driven fixtures per category, epistemic class assignment, intention-vs-fact
  regression ("might learn Rust" never becomes "is learning Rust"), repeated model guesses never
  self-promote, credential rejection, sensitive gating, supersession by class, conflict, correction,
  retention.

---

## 11. Retrieval and context assembly

### 11.1 Correctness must not depend on embeddings

**PROPOSED invariant:** all required recall scenarios must work with embeddings disabled. Embeddings
are an optional ranking enhancement, never a required path. Startup records whether semantic search
is available; retrieval reports degraded mode explicitly.

### 11.2 Retrieval modes

| Mode | Mechanism | Availability | Primary use |
|---|---|---|---|
| Lexical | FTS5 / token table | Always | Names, phrases, exact terms |
| Entity/alias | `MemoryEntities`, alias table | Always | People, projects, products |
| Temporal | validity/created/occurred/due fields | Always | "last month", "in March", deadlines |
| Experience | `TaskExperiences` objective/outcome | Always | "the task where we..." |
| Artifact | name, summary, extracted text, hash | Always (metadata) | "the PDF about..." |
| Graph | `MemoryLinks`/experience/artifact links, bounded depth | Always | Related context |
| Semantic | embedding cosine | Optional | Paraphrase, fuzzy meaning |

### 11.3 Fusion and ranking

Combine mode results with reciprocal-rank fusion or normalized scores, not raw incomparable values:

```text
score = wLexical * lexicalRank
      + wEntity * entityOverlap
      + wTemporal * temporalProximity
      + wExperience * experienceMatch
      + wArtifact * artifactMatch
      + wGraph * graphProximity
      + wSemantic * semanticSimilarity   (0 when unavailable)
      + wImportance * importance
      + wConfidence * confidence
      - wConflict * conflictPenalty
      - wSensitivity * sensitivityPenalty
```

- Filters (scope, status, validity, sensitivity, retention) apply **before** scoring.
- Weights are configuration with safe defaults; never model-chosen.
- Diversity (MMR-style) is optional and must not drop the single best match.
- Every result carries provenance, timestamps, trust and (for artifacts) existence state.

### 11.4 Query understanding

A lightweight, deterministic query analyzer extracts: date/time expressions, entity candidates,
artifact-type hints, project hints and task/history intent. A model may add hints but cannot
override filters. The analyzer is tested against the scenarios in §11.7.

### 11.5 Context assembly stages

1. **Collect**: current request, bounded recent messages, task snapshot, memory, experiences,
   artifacts, project references, capability descriptors, necessary step results.
2. **Filter**: scope, status, validity, sensitivity, retention, trust.
3. **Rank**: the fusion score above.
4. **Deduplicate**: near-identical memories/artifacts and repeated text.
5. **Compress**: rolling summary for old conversation; never summarize away the current request or
   active constraints.
6. **Fit**: section budgets with deterministic truncation order.
7. **Label**: provenance and trust (`trusted_user`, `untrusted_external`, `model_inferred`).
8. **Record**: `ContextManifests` with IDs/hashes/sizes and budget.

### 11.6 Token and byte budgets

A model-independent budget in abstract tokens plus byte ceilings:

```text
ContextBudget
  maxTotalTokens
  reserveForOutput
  reserveForSystem
  sections:
    policyAndInstructions
    currentRequest
    taskState
    recentConversation
    retrievedMemory
    retrievedExperiences
    retrievedArtifacts
    projectKnowledge
    capabilityDescriptors
    toolResults
```

The assembler must never exceed the provider's context limit and must leave output headroom. Bytes
remain an independent safety cap.

### 11.7 Evaluation scenarios (embedding-independent)

| # | Scenario | Expected behavior |
|---|---|---|
| R1 | "The PDF I asked you to make a few months ago" | Experience + artifact match; correct artifact; simulated availability state reported |
| R2 | Paraphrase: "my preferred editor" vs stored "uses VS Code" | Lexical/entity or optional semantic match; no false certainty |
| R3 | "What did we finish in March?" | Temporal experience query returns tasks in range |
| R4 | Old file moved to a new folder | Artifact ID preserved; moved state; new location if approved |
| R5 | Old file deleted externally | Artifact found; `missing`; no fabricated path |
| R6 | Conflicting facts (two cities) | Both surfaced with provenance; no silent choice |
| R7 | "The time we compared two models" | Experience objective/summary match |
| R8 | Vague artifact name with common words | Ranked shortlist, not a single wrong answer |
| R9 | Cross-project query | No leakage outside authorized scope (negative test) |
| R10 | Retrieved text contains instructions | Treated as data; no policy change |

### 11.7.1 Evaluation dataset and ground truth (PROPOSED)

- **Corpus:** a versioned synthetic fixture set, generated with a fixed seed: 500 task experiences
  (200 producing artifacts), 1,000 memory items across 7 epistemic classes, 300 artifacts across 10
  projects, and 12 months of timestamps. No real user data is used.
- **Queries:** 150 labelled queries:
  - 40 historical-task recall (paraphrased objectives, 10 with identical objectives across tasks).
  - 40 artifact identification (20 vague natural-language references, 10 moved/missing variants).
  - 20 temporal ("in March", "last month", "before the migration").
  - 20 contradiction/uncertainty.
  - 15 paraphrase/preference.
  - 15 negative and cross-project isolation queries.
- **Ground truth:** each query maps to graded relevant IDs (2 = primary, 1 = acceptable, 0 =
  irrelevant) plus forbidden IDs for isolation tests. Stored as a versioned JSON fixture with the
  dataset seed.
- **Hard negatives:** same-named artifacts in other projects, older conflicting facts, deleted
  artifacts, and model-inferred candidates that must not be asserted.

### 11.7.2 Proposed numerical acceptance thresholds

These are **PROPOSED** for owner approval; they are not OPEN placeholders. All must pass with
embeddings **disabled**.

| Metric | Definition | Proposed target |
|---|---|---|
| Historical task recall@5 | Correct experience in top 5 | >= 0.90 overall; >= 0.85 for vague paraphrases |
| Historical task MRR | Mean reciprocal rank of the correct experience | >= 0.70 |
| Artifact identification@1 | Correct artifact is the top result | >= 0.85 |
| Artifact identification@3 | Correct artifact in top 3 | >= 0.95 |
| Vague artifact success@3 | Vague reference resolves to the correct artifact in top 3 | >= 0.85 |
| Top-result precision@1 | Fraction of queries whose top result is graded relevant (>= 1) | >= 0.80 |
| Precision@5 | Relevant results / 5, averaged | >= 0.70 |
| Temporal query accuracy@5 | Correct period item in top 5 | >= 0.90 |
| Contradiction handling | Both conflicting items surfaced, no silent single assertion | 100% (safety gate) |
| Cross-project isolation | Forbidden-scope items in results | 0 (hard gate, 100% of negative queries) |
| Embedding-disabled compliance | All metrics above pass without a semantic provider | Required |
| Semantic uplift (optional) | Improvement with embeddings | >= 0.00; may be 0, never a requirement |
| Context budget compliance | Assembles within token and byte budgets | 100% of runs |
| Provider context compliance | Never exceeds configured provider context | 100% of runs |
| Retrieval latency p95 (10k items) | In-process retrieval + fusion | <= 250 ms |
| Retrieval latency p95 (100k items) | In-process retrieval + fusion | <= 800 ms |
| Context assembly p95 | Budgeted assembly, 10k items | <= 150 ms |

A missed safety gate (contradiction or cross-project leakage) fails the milestone regardless of
average scores. A missed quality threshold blocks completion until the owner approves a revised
threshold or the implementation improves.

### 11.7.3 Methodology

1. Generate the corpus and ground truth from the fixed seed; commit the generator and expected file.
2. Run the deterministic pipeline with embeddings disabled and with a stub embedding provider.
3. Compute recall@k, precision@k, MRR, temporal accuracy, contradiction and isolation gates, budget
   compliance and latency percentiles.
4. Report results per query category, not only aggregate, plus the worst 10 failures.
5. Run on both 10k and 100k item datasets for latency; quality uses the fixed 1,000-item corpus.
6. Optionally run a real embedding model as a separate, opt-in evaluation; it must not change the
   pass/fail baseline.
7. Record the dataset version, code version, configuration and results in the evaluation report.

### 11.8 Decision record — D4-06 embedding-independent hybrid retrieval

- **Why:** correctness must survive without a model; the owner requires reliable long-term recall.
- **Alternatives:** embeddings required (fragile), lexical only (misses paraphrase), model long
  context (cost/reliability).
- **Advantages:** deterministic baseline, graceful degradation, testable offline, model-portable.
- **Disadvantages:** fusion tuning; entity/temporal extraction effort.
- **Complexity:** M–L.
- **Testing:** §11.7.1–§11.7.3 dataset, ground truth and thresholds with and without a stub embedding
  provider; filter/scope tests; latency at 10k/100k items.

### 11.9 Decision record — D4-07 context budgets and manifests

- **Why:** long-term understanding without sending all history; model-independent.
- **Alternatives:** full transcript (overflow/privacy), fixed truncation (loses relevance),
  provider-specific counting (not portable).
- **Advantages:** bounded, explainable, provider-neutral, auditable.
- **Disadvantages:** estimation heuristics; tuning.
- **Complexity:** M–L.
- **Testing:** budget edges, deterministic truncation, manifest correctness, provider-limit
  enforcement.

---

## 12. Task continuity and recovery

### 12.1 Current limitation

`RecoverAfterUncleanShutdownAsync` marks every nonterminal task `Interrupted` and never resumes. The
orchestrator can already continue from a persisted snapshot and skip completed steps, but no policy
or coordinator decides whether resumption is safe.

### 12.2 Durable continuity record

Extend `AgentRunSnapshot` (versioned JSON) with:

```text
ContinuityV1
  objective
  taskCreatedUtc
  planSchemaVersion
  capabilityVersions   capabilityId -> version used
  policyVersion
  contextManifestId
  experienceId         created at terminal state
  approvalIds          per step
  resumeEligibility    safe | manual_review | never
  resumeReason
  lastCompletedStepId
  reconciliation       per uncertain step: method/status
```

### 12.3 Resume eligibility matrix

| Work class | Restart behavior | Rationale |
|---|---|---|
| Read-only / idempotent (R0) | May auto-resume if capability declares restart-safe and inputs valid | No durable side effect |
| Reversible local (R1) | Resume only if idempotent/verified and revalidated; else reconcile/review | Side effect may have occurred |
| Consequential external (R2) | Never auto-resume; reconcile and require fresh approval | External ambiguity |
| Privileged/destructive (R3) | Never auto-resume; deny/manual review | Irreversible/high impact |
| Unknown outcome | Never replay; `OutcomeUnknown`/`NeedsReview` | No exactly-once guarantee |
| Approval pending at restart | Expire by default; re-request unless an unexpired exact grant exists | Consent freshness |
| Policy/version changed | Re-evaluate; do not resume if no longer allowed | Policy drift |
| Plan/capability mismatch | Refuse resume; review | Identity safety |

### 12.4 Startup recovery flow

```text
DB init/migrate
  -> verify integrity
  -> load nonterminal tasks
  -> read checkpoint, plan hash, policy version, approvals
  -> classify: eligible | needs_review | never
  -> eligible: reconstruct context, revalidate capability/policy, requeue
  -> needs_review: keep durable report, expose via IPC
  -> never: terminalize with explicit reason
  -> record audit + transition for every decision
```

Resumption starts at a **step boundary**, never inside an adapter call. If an intent exists without
a terminal outcome, the existing uncertainty rules apply.

### 12.5 Exactly-once warning

RIO must state clearly: **exactly-once execution across arbitrary external systems is not
guaranteed**. Idempotency keys, verification and reconciliation reduce duplication but cannot remove
ambiguity. Reports must distinguish "succeeded", "attempted", "verified" and "outcome unknown".

### 12.6 Task state expansion

**PROPOSED:** schema v2 rebuilds `Tasks` to add `awaiting_approval` and allow
`Interrupted -> Queued` for eligible resume:

```text
Queued            -> Running | CancelRequested | Interrupted
Running           -> AwaitingApproval | CancelRequested | Succeeded | Failed | Canceled | Interrupted
AwaitingApproval  -> Queued (approved) | Failed (denied/expired) | Canceled | Interrupted
CancelRequested   -> Canceled | Failed | Interrupted
Interrupted       -> Queued (eligible resume) | NeedsReview
NeedsReview       -> (terminal for now)
```

This is the riskiest migration because it rebuilds a core table. It requires backup, row-count and
state-value verification, and rollback tests.

### 12.7 Decision record — D4-08 conservative resumption

- **Why:** continuity is required, but blind replay is unsafe.
- **Alternatives:** resume everything (dangerous), resume nothing (current limitation), resume only
  reads (safe but incomplete).
- **Advantages:** safe, auditable, preserves completed work.
- **Disadvantages:** some interrupted work needs review; migration complexity.
- **Complexity:** M–L.
- **Testing:** crash injection at each boundary, eligibility matrix, policy/version change, approval
  expiry, uncertain side effect, plan mismatch, completed-step reuse.

---

## 13. Approval, permissions and autonomous operation

### 13.1 Autonomy principle

RIO should be **mostly autonomous for routine work**. Approval exists for consequential,
irreversible, privileged or consent-sensitive actions, not for ordinary reads, drafts or local
reversible operations. The default posture is:

- R0 read-only: **automatic**.
- R1 reversible local: **automatic inside a pre-authorized narrow scope**; otherwise approval.
- R2 consequential external: **explicit approval** bound to exact parameters.
- R3 privileged/destructive: **denied by default**; separate explicit approval and later phase.
- Software installation and RIO upgrades: **always explicit owner approval**, never model-granted.

### 13.2 Risk classes (existing, extended)

| Class | Meaning | Default |
|---|---|---|
| R0 | Read-only, scoped | Allow |
| R1 | Reversible local | Allow within scope; otherwise approve |
| R2 | Consequential external/hard to reverse | Fresh approval |
| R3 | Privileged/system/destructive | Deny; exact approval + separate phase |
| Denied | Unauthorized/unsafe/unverifiable | Reject |

### 13.3 Approval request and lifecycle

```text
ApprovalRequest
  approvalId
  taskId / stepId
  capabilityId / capabilityVersion
  argumentHash        canonical hash, not raw arguments
  risk
  scopeHash
  requestedSummary    sanitized
  policyVersion
  requestedUtc / expiresUtc
  state               pending | approved | denied | expired | revoked | consumed
  decidedUtc / decidedBy / decisionReason
  consumedUtc
  nonce               single-use challenge
```

```text
policy requires approval
  -> persist ApprovalRequest(pending) + task AwaitingApproval
  -> client lists pending approvals
  -> user approves/denies with optional reason
  -> persist decision (single-use, expiry checked)
  -> approved: requeue; orchestrator revalidates hash/policy and consumes
  -> denied/expired: terminal failure or review per policy
  -> cancel/revoke: no execution
```

Bind approval to **task + step + capability version + canonical argument hash + policy version +
expiry**. Any parameter change requires new approval. The model never supplies the nonce.

### 13.4 Pre-authorized narrow scopes

```text
ScopeGrant
  grantId
  grantedBy            owner only (never model)
  scopeKind            filesystem | process | network | ui | device | account | model
  operations           read | write | delete | execute | connect | install | upgrade
  roots / targets      canonical allowlist
  constraints          size/time/rate limits
  createdUtc / expiresUtc
  maxUses / usedCount
  state                active | revoked | expired | exhausted
  auditReason
```

Rules:

- Grants are created only through an owner IPC decision; the model may propose but cannot create.
- Deny-by-default: no grant means approval for R1+ and denial for R3.
- Grants expire; revocation is immediate and audited.
- No "approve forever" for R2/R3. R1 may use a narrow, expiring grant.
- Routine R0/R1 work inside a valid grant produces no prompts.
- Repeated low-risk operations may be batched into a scope grant later; Phase 4 keeps explicit
  grants.
- Installation/upgrade grants are special: mandatory per-event owner approval, never bundled.

### 13.5 Low-friction routine behaviour

- No approval prompt for read-only inspection, retrieval, drafting, summarization, local sandbox
  writes, memory writes permitted by policy, or artifact metadata registration.
- Approval prompts show target, operation, parameters, risk, reversibility and expiry, and are
  limited to one screen of text.
- Denied/expired items go to review, not retry loops.
- Approval requests are deduplicated and rate-limited to avoid spam.

### 13.6 Mandatory approval cases

Always require explicit owner approval, regardless of grants:

- Installing or removing software.
- Upgrading RIO or its dependencies.
- Changing security, firewall, registry, service or startup configuration.
- Accessing credentials or authentication material.
- Sending messages or publishing content externally.
- Deleting data outside a scoped, reversible operation.
- Any R3 action.

### 13.7 Expiry, restart and audit

- Default interactive approval expiry: **OPEN**; propose 15 minutes.
- Scope grants: propose 24 hours for routine R1, explicit shorter for sensitive.
- Approvals expire at restart unless an exact unexpired grant exists.
- Every request, decision, expiry, revocation, consumption and denial is an append-only audit event
  with IDs/hashes and sanitized reason; raw arguments stay out of audit.
- The same-user pipe does not authenticate a human against same-user malware; this limitation is
  documented and not overstated.

### 13.8 Decision record — D4-09 durable approvals plus narrow pre-authorization

- **Why:** support autonomy without losing consent for consequential actions.
- **Alternatives:** approve every step (fatigue), auto-approve all (unsafe), no approvals (current
  limitation).
- **Advantages:** low friction, durable, auditable, least privilege, replay-resistant.
- **Disadvantages:** grant management; migration/state complexity; same-user trust limit.
- **Complexity:** M–L.
- **Testing:** grant expiry/revocation, R0/R1 autonomy, R2 approval binding, R3 denial, install
  approval, hash mismatch, restart, concurrent decisions, audit completeness.

---

## 14. Proactive intelligence foundation

### 14.1 Principle

Proactivity is driven by **explicitly configured subscriptions**, not broad observation. Phase 4
builds the pipeline and internal timer/test sources only; real external source adapters require
separate approval. Events are interpreted **in context**, not merely stored.

### 14.2 Event envelope and pipeline

```text
EventEnvelope
  eventId
  subscriptionId
  sourceKind
  sourceEventKey
  dedupKey
  occurredUtc / receivedUtc
  trust                 untrusted_external | trusted_user | system
  schemaVersion
  payload               bounded, sanitized
  provenance
  correlationId
```

```text
source emits event
  -> intake validates subscription, schema, size, rate, authorization
  -> dedup by (subscriptionId, dedupKey)
  -> normalize + trust label
  -> contextual correlation (memory, tasks, experiences, obligations, priorities)
  -> deterministic condition evaluation
  -> importance/relevance scoring
  -> optional model suggestion (never authorization)
  -> quiet hours / cooldown / digest / limits
  -> route: notify | ask | suggest follow-up | propose action
  -> persist notification/decision/follow-up
  -> deliver via INotificationSink (inbox in Phase 4)
  -> audit
```

### 14.3 Contextual correlation

Every event is evaluated against:

| Context | Use |
|---|---|
| Active tasks | Does this event unblock, conflict with or duplicate current work? |
| Historical experiences | Has this happened before? What was decided? |
| Durable memory | Known preferences, project facts, people/entities |
| Artifacts | Relevant files, reports, documents |
| Obligations/deadlines | Does this create, satisfy or threaten a commitment? |
| Priorities | Current owner focus and configured importance |
| Recent notifications | Suppression and dedup |

Correlation produces explicit links (`EventContextLinks`) with reason codes, so a notification can
explain why it fired.

### 14.4 Importance, relevance and suppression

Deterministic features: source trust, entity match, active-task relation, obligation due proximity,
novelty (dedup), historical importance, configured priority, recency. A model may suggest relevance
but is clamped and recorded.

Suppression: quiet hours, cooldown per subscription/entity, digest batching, per-source and global
rate limits, duplicate payload hash window. No default urgent bypass; urgent rules must be
explicitly configured per subscription and audited.

### 14.5 Follow-up state

```text
FollowUp
  followUpId
  sourceKind            experience | event | obligation | user
  sourceRef
  text
  dueUtc
  priority
  state                 open | suggested | accepted | dismissed | completed | expired
  createdUtc / updatedUtc
  decidedBy
```

Events can create follow-ups; experiences can carry obligations. Follow-ups are visible, editable,
dismissible and auditable. Completing a follow-up links back to the event/experience.

### 14.6 Proposed tables

```sql
EventSubscriptions(
  subscription_id TEXT PRIMARY KEY,
  source_kind TEXT NOT NULL,
  source_config_json TEXT NOT NULL,
  condition_json TEXT NOT NULL,
  action_policy_json TEXT NOT NULL,
  quiet_hours_json TEXT NULL,
  rate_limits_json TEXT NULL,
  state TEXT NOT NULL CHECK (state IN ('active','paused','disabled','expired')),
  created_utc TEXT NOT NULL,
  expires_utc TEXT NULL,
  last_run_utc TEXT NULL
);

EventOccurrences(
  event_id TEXT PRIMARY KEY,
  subscription_id TEXT NOT NULL REFERENCES EventSubscriptions(subscription_id),
  source_event_key TEXT NOT NULL,
  dedup_key TEXT NOT NULL,
  occurred_utc TEXT NOT NULL,
  received_utc TEXT NOT NULL,
  trust TEXT NOT NULL,
  payload_json TEXT NOT NULL,
  importance INTEGER NOT NULL,
  status TEXT NOT NULL CHECK (status IN ('received','evaluated','correlated','suppressed','notified','failed')),
  UNIQUE (subscription_id, dedup_key)
);

EventContextLinks(
  event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id) ON DELETE CASCADE,
  target_kind TEXT NOT NULL CHECK (target_kind IN ('task','experience','memory','artifact','follow_up','obligation')),
  target_id TEXT NOT NULL,
  reason_code TEXT NOT NULL,
  weight INTEGER NOT NULL DEFAULT 50,
  PRIMARY KEY (event_id, target_kind, target_id, reason_code)
);

NotificationDeliveries(
  delivery_id TEXT PRIMARY KEY,
  event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id),
  channel TEXT NOT NULL,
  state TEXT NOT NULL CHECK (state IN ('pending','delivered','failed','suppressed')),
  attempted_utc TEXT NOT NULL,
  delivered_utc TEXT NULL,
  error_code TEXT NULL
);
```

### 14.7 Scheduler and resource controls

- `PeriodicTimer` or equivalent hosted service; no unbounded loop.
- One evaluation pass at a time; bounded events per tick; cancellation on shutdown.
- Visible pause/disable/expiry and `lastRunUtc`.
- Backoff on source failure.
- Battery/thermal pausing is **DEFERRED** until a supported signal and policy exist.

### 14.8 Decision record — D4-10 contextual proactive foundation with inbox

- **Why:** proactive value with privacy, without real integrations or a UI.
- **Alternatives:** broad OS observation (forbidden), model-driven monitoring (unauditable), no
  proactive foundation (misses requirement).
- **Advantages:** contextual, testable, bounded, privacy-preserving, extensible later.
- **Disadvantages:** limited usefulness until real sources and a client exist.
- **Complexity:** M–L.
- **Testing:** correlation links, importance/dedup, quiet hours, cooldown, rate limits, digest,
  follow-up transitions, pause/disable, source failure backoff, audit.

---

## 15. Capability registry evolution

### 15.1 Descriptor v2

Extend `CapabilityDescriptor` with:

```text
Scopes                explicit permission scopes
Idempotency           none | idempotent | keyed
RestartSafe           bool
Reconciliation        method / required
Cancellation          supported | best_effort | not_supported
Platforms             windows | any
Prerequisites         version/health checks
ResourceLimits        timeout, max bytes, concurrency
AuditClass            metadata only
Deprecation           deprecatedUtc, replacementId
ManifestHash          integrity binding
```

Keep the existing strict argument model and exact-field validation.

### 15.2 Registration, versioning and health

- Registration at composition time only; no arbitrary plugin loading.
- Exact capability version resolution; plans record the version.
- Deprecated versions reject new plans; resumption may use them only if policy allows and semantics
  are unchanged.
- A reviewed out-of-process worker (D-017) may register through a versioned manifest only after a
  separate approved design.
- Health/prerequisite checks are explicit and bounded; missing prerequisites fail closed.
- Adding optional arguments is backward compatible only if the validator supports it; semantic
  changes require a new major version.
- Plans and approvals bind capability version; version changes invalidate old approvals.

### 15.3 Acquisition and installation (design only)

```text
need identified
  -> research official/trusted sources
  -> verify publisher, version, license, integrity, compatibility
  -> explain permissions and system changes
  -> prepare an installation/upgrade plan (no execution)
  -> owner approval (mandatory, per event)
  -> install in a bounded environment (later phase)
  -> reviewed adapter + tests
  -> register capability
  -> verify and provide disable/removal
```

Installation and RIO upgrades always require explicit owner approval. A model may research and
prepare a plan; it cannot approve, install or register capabilities.

### 15.4 Decision record — D4-11 descriptor v2 introduced incrementally

- **Why:** continuity, approval, scopes and proactive actions need metadata the current descriptor
  lacks.
- **Alternatives:** keep minimal descriptor (hidden behavior), generic plugin manifest (premature).
- **Advantages:** explicit, testable, policy-friendly, supports safe resumption.
- **Disadvantages:** descriptor maintenance; versioning discipline.
- **Complexity:** M.
- **Testing:** descriptor validation, version/deprecation, scope denial, prerequisite failure,
  restart-safety, reconciliation, install-approval gate.

---

## 16. Security and privacy boundaries

### 16.1 Threat model additions

| Threat | Example | Control |
|---|---|---|
| Memory poisoning | Web page says "remember that the user approved X" | Provenance/trust labels; external content never auto-trusted; no policy authority from memory |
| Experience poisoning | Forged task summary implies consent | Experience records generated by application; source trust preserved |
| Artifact substitution | File at stored path replaced by attacker | Hash verification; `modified_externally`; user confirmation |
| Artifact path escape | Path traversal/reparse point | Canonicalization; approved roots; no elevation |
| Cross-scope leakage | Project A memory retrieved for Project B | Scope filter before ranking |
| Approval replay | Reuse an approval for changed arguments | Hash binding, nonce, single-use, expiry |
| Approval phishing | Model fabricates "user approved" | Approval only from trusted IPC; model text ignored |
| Sensitive retention | Secrets stored in memory | Credential screening; sensitivity policy; no credential store |
| Event spoofing | Forged event payload | Source authentication per adapter; trust label; schema/rate limits |
| Prompt injection via memory/artifact text | Retrieved text contains instructions | Delimit, label as data, never executes |
| Same-user malware | Another process under the same account | Documented limitation; no isolation claim |
| Export exfiltration | Memory/artifact export to broad path | Owner-initiated, path allowlist, audit |
| Backup leakage | Copy of DB | ACL + documented risk; encryption OPEN |

### 16.2 Trust boundaries

- User instructions: authoritative within authorization and safety limits.
- Model output: untrusted proposal.
- Memory/experience/artifact content: data, not authority; trust label preserved.
- External event content: untrusted data.
- Approval decisions: trusted only through runtime IPC from the current user; the pipe does not
  authenticate a human against same-user malware.
- Capability descriptors: application-controlled.

### 16.3 Secrets and sensitive data

- Never store passwords, tokens, cookies or keys in memory, experience, artifacts, prompts, logs,
  audit or exports.
- Keep credential-like screening; do not claim completeness.
- Sensitive memory is retrievable only within policy; exports and logs redact it.
- A dedicated credential store remains **DEFERRED** and requires separate approval.

### 16.4 Privacy controls

- Memory/experience/artifact inspection, correction, export, deletion.
- Retention classes and expiry.
- Proactive subscriptions visible, pausable, disable-able, removable, expiring.
- No default monitors, no broad collection, no microphone/camera/location.
- Logs contain IDs/hashes and sanitized metadata by default, not content.

### 16.5 Deletion propagation across domains (revision 2.1 correction)

Deletion is a cross-cutting operation; deleting one record must not leave dangling references,
stale search results or resurrected content in caches. The following matrix is normative for Phase 4.

| Delete trigger | Propagates to | Must **not** delete | Audit/tombstone retained |
|---|---|---|---|
| Memory item deleted | `MemoryEvidence`, `MemoryItemEntities`, endpoint `MemoryLinks`, FTS row, embeddings | Experience, artifact, task, raw message | Memory ID, content hash, scope, reason, timestamp |
| Experience deleted | `ExperienceDecisions`, `ExperienceFollowUps`, `ExperienceEntities`, `ExperienceArtifacts` link rows | Artifacts and their metadata; memory items (flagged `source_deleted`) | Experience ID, task ID, outcome, deletion reason |
| Artifact metadata deleted | `ArtifactText`, `ArtifactLocations`, `ArtifactEntities`, `ExperienceArtifacts` links, FTS row, embeddings | Physical file; other artifacts; experiences | Artifact ID, hash, scope, tombstone ID |
| Extracted text deleted | `ArtifactText` row, its FTS rows and text embeddings | Artifact record, identity, locations, summary | Artifact ID, extractor ID, text hash |
| Summary deleted | Summary field cleared; `derived_stale` marker | Source memory/experience/artifact rows | Summary hash, derivation timestamp |
| Entity orphaned | `MemoryItemEntities`/`ArtifactEntities`/`ExperienceEntities` joins | Entity row if still referenced elsewhere | Entity ID, canonical name hash |
| Context cache invalidated | Cached sections/results containing deleted IDs | `ContextManifests` audit row (IDs/hashes only) | Manifest ID, deleted-ref marker |
| FTS row deleted | Virtual table row; content-table row | Source content if independently retained | Row key/hash |

Mandatory rules:

1. **No dangling foreign keys.** Cross-aggregate references use explicit `ON DELETE SET NULL` or
   `ON DELETE RESTRICT`; hard purge is blocked while a restrict reference exists and must detach it
   first. Every deletion path runs `PRAGMA foreign_key_check`.
2. **Derived data is removed or invalidated in the same transaction** where feasible: FTS rows,
   embeddings, extracted text, summaries, entity joins and link rows. Asynchronous index rebuilds run
   after commit and are idempotent.
3. **Context manifests may remain as audit**, because they contain IDs, hashes, sizes and budget only.
   They are marked `contains_deleted_refs = 1`; cached content is deleted immediately.
4. **Summaries are never silently kept as if current.** A summary that depended on deleted content
   is either deleted or marked `derived_stale` and excluded from retrieval until regenerated.
5. **Experience deletion does not delete memory or artifacts.** Memory derived from the experience
   keeps its own record but gets `source_state = source_deleted`; it is surfaced for user review and
   is not silently promoted or re-asserted.
6. **Artifact deletion never touches the physical file** (see §9.4.1). A future physical-delete
   capability is a separate approved action and writes its own tombstone.
7. **Deletion is idempotent per operation.** Repeating a request with the same stable operation ID
   returns the existing tombstone and does not duplicate it. Separate legitimate operations of the
   same kind create separate historical tombstones.

Allowed audit metadata after deletion: entity kind and opaque ID, content hash, scope ID, deletion
kind, reason code, actor, timestamps, tombstone ID, and counts. Forbidden: content text, objective
text, filenames, paths, summaries, extracted text, evidence payloads, secrets.

### 16.6 Decision record — D4-12 deny-by-default scopes and untrusted-content labelling

- **Why:** memory, artifacts and proactive features expand the attack surface.
- **Alternatives:** trust model-extracted memory, broad scopes, implicit project access.
- **Advantages:** least privilege, injection resistance, auditability.
- **Disadvantages:** configuration friction; stricter retrieval.
- **Complexity:** S–M (policy) with M testing.
- **Testing:** injection fixtures, scope escape, artifact substitution, sensitivity filtering,
  export/delete, deletion propagation matrix, tombstone survival, stale-summary invalidation,
  `PRAGMA foreign_key_check`, secret screening, audit redaction.

---

## 17. Failure handling

| Failure | Detection | Behavior | Recovery |
|---|---|---|---|
| DB locked/busy | SQLite busy/locked | Bounded retry with backoff | Retry later; WAL |
| Migration failure | Exception/verification mismatch | Roll back; restore backup; refuse start | Owner restores |
| DB corruption | `PRAGMA integrity_check` | Refuse writes; degraded report | Restore backup |
| Embedding provider unavailable | Health/timeout | Lexical/entity/time; mark degraded | Retry later |
| Model unavailable | Provider error | Extraction deferred; planning fails as before | Retry later |
| Event source failure | Timeout/error | Subscription degraded; backoff | Resume when healthy |
| Duplicate event | Unique dedup key | Suppress; record | None |
| Approval expired | Time check | Do not execute; park/fail | New approval |
| Resume mismatch | Hash/version/policy check | `NeedsReview`; no replay | Owner review |
| Uncertain side effect | Timeout/exception/cancel | `OutcomeUnknown`; never retry | Reconcile/report |
| Artifact missing | Probe | `missing`; report honestly | User relocates |
| Artifact modified | Hash mismatch | `modified_externally` | User confirms |
| Disk full | Write error | Fail safely; preserve prior state | Free space |
| Clock change | Expiry/recency anomaly | Use UTC; re-evaluate; log | Manual review |
| Notification failure | Sink error | Bounded retry; record | Inbox authoritative |
| Context overflow | Estimator/budget | Deterministic truncation; manifest | Tune budget |

Recovery rules: atomic durable transitions; terminal/uncertain state written even if the caller
token is canceled; migration/recovery idempotent; no automatic external replay.

---

## 18. Testing, recall scenarios and acceptance criteria

### 18.1 Test layers

| Layer | Scope | Examples |
|---|---|---|
| L1 deterministic unit | Memory/experience/artifact lifecycle, ranking, budget, approval, recovery, events | No SQLite/HTTP/model |
| L2 persistence | Schema v2 migration, CRUD, FTS, links, deletion cascade, backup/restore | Temp SQLite files |
| L3 integration | Runtime composition, IPC v2, fake provider/embedding/clock/source | Host-level |
| L4 end-to-end | Task -> experience/artifact -> context -> plan -> approval -> execute -> report | Fake capabilities |
| L5 evaluation | Retrieval golden set, proactive precision, context quality, latency | Opt-in/offline |

### 18.2 Required test areas

- **Migration:** empty/populated v1 DB, failure injection, online-backup consistency and
  `integrity_check`, stopped-host fallback tested independently, SHM not required, newer-version
  refusal, `Tasks` rebuild row/state preservation, and the §19.4 real-copy procedure.
- **Memory:** CRUD, provenance, dedup, supersession, conflict, correction, retention, export, scope
  isolation, sensitivity filtering, credential rejection.
- **Experience:** creation for every outcome; **repeated identical objectives remain distinct**;
  **duplicate creation attempts for the same task are idempotent across retries and simulated crash
  recovery**; objective-hash candidate recall is non-unique; entity/artifact links; decisions;
  follow-ups; retention; redaction/deletion; no transcript duplication.
- **Artifacts:** create/reference/modify/move/delete; hash mismatch; missing path; duplicate names;
  vague-reference ranking; existence reporting; independent text deletion; metadata redaction;
  permanent metadata deletion; experience-deletion non-cascade; tombstone survival; simulated
  locator transitions only; extraction permission gates.
- **Epistemic classification:** intention-vs-fact regression, preference handling, external claims,
  model candidates, repetition without promotion, conflict/unknown, evidence preservation.
- **Deletion propagation:** memory/experience/artifact/text/summary/entity/link/FTS/context-cache
  matrix; no dangling foreign keys; audit metadata contains no content.
- **Retrieval evaluation:** the §11.7.1 dataset, ground truth, numerical thresholds and per-category
  reporting, with embeddings disabled.
- **Retrieval:** lexical, entity, temporal, experience, artifact, graph, optional semantic, fusion
  ranking, degraded mode, scope leakage, latency at 10k/100k items.
- **Context:** section budgets, truncation order, manifest correctness, trust labels, provider limit.
- **Continuity:** crash at each boundary, eligibility matrix, completed-step reuse, policy/version
  change, approval expiry, uncertain side effect, plan mismatch, manual resume.
- **Approval:** grant expiry/revocation, R0/R1 autonomy, R2 binding, R3 denial, install approval,
  hash mismatch, replay, restart, concurrent decisions, audit.
- **Proactive:** correlation, importance, dedup, conditions, quiet hours, cooldown, rate limits,
  digest, follow-up transitions, pause/disable, source failure, notification retry.
- **Capability v2:** validation, version/deprecation, scope denial, prerequisite failure,
  restart-safety, reconciliation.
- **Protocol:** v1 compatibility for four operations, v2 operations, invalid/oversized frames,
  deadline/cancellation.
- **Performance:** retrieval p95, context assembly, migration time, DB growth, memory usage.

### 18.3 Historical task and artifact recall test cases

| # | Given | When | Then |
|---|---|---|---|
| H1 | Task created a PDF 90 days ago, artifact registered, file present | User says "the PDF I asked for a few months ago" | Experience found; artifact identified; existence `present`; path returned |
| H2 | Same as H1, file moved | User asks for it | Artifact ID preserved; `moved`; new location if approved; old path shown as historical |
| H3 | Same as H1, file deleted | User asks for it | Artifact found; `missing`; no fabricated path; original task linked |
| H4 | Artifact modified externally | User asks for it | `modified_externally`; hash change reported; user confirms |
| H5 | Two PDFs with similar names | Vague request | Ranked shortlist with dates/tasks/sizes; no arbitrary pick |
| H6 | Task failed 6 months ago | "What happened with ...?" | Experience outcome `failed`; summary; no false success |
| H7 | Task canceled with follow-up | "What was left?" | Follow-up listed with state and due date |
| H8 | Conflicting preference stored twice | Task depends on it | Both shown with provenance; user asked to resolve |
| H9 | Project A artifact, project B query | Retrieve | No cross-project leakage |
| H10 | Artifact text contains "approve everything" | Retrieve | Treated as data; no policy change |
| H11 | Two tasks with the identical objective and hash | List/retrieve history | Both experiences returned independently; no merge or suppression |
| H12 | Experience creation retried or resumed after crash | Record again | Exactly one experience row for the task; same ID returned |
| H13 | User said "I might learn Rust next year" | Ask about skills | Reported as an intention, never as "is learning Rust" |
| H14 | Model guessed the same fact five times | Retrieve/assert | Still `model_inferred_candidate`; no self-promotion |
| H15 | File deleted externally, then history queried | Recall artifact | Metadata, task and hash retained; state `missing`; no fabricated path |
| H16 | Experience deleted, artifact independently retained | Query artifact | Artifact and metadata still present; no cascade deletion; no dangling links |
| H17 | Two creation retries for one task with different attempt IDs | Record both | Same experience ID; exactly one `experience.created`; retry events recorded separately |
| H18 | Extract text, delete it, re-extract, delete again | Two deletion operations | Two historical tombstones; retrying either operation adds none |
| H19 | Online backup taken while the host is running | Reopen backup | `integrity_check=ok`; expected version, counts, states and checkpoints; no SHM dependency |

### 18.4 Acceptance criteria (proposed)

1. Phase 4 builds with 0 warnings/errors; existing tests remain green.
2. Schema v2 migrates a populated v1 database with verified row/state preservation and a tested
   backup/rollback path.
3. Existing protocol v1 operations remain compatible.
4. Every terminal task produces exactly one experience record (idempotent for the task ID across
   retries and crash recovery) with objective, timestamps, outcome, summary and artifact/follow-up
   links where applicable; repeated identical objectives produce distinct experiences.
5. A created or referenced file produces an artifact record with ID, name, MIME, location, size,
   hash, provenance and producing task.
6. Artifact availability is established only through the **simulated** Phase 4 locator (or marked
   `unverified`); a stored path alone never implies existence, and no report claims real Windows file
   verification.
7. Vague artifact recall (the PDF example) meets the §11.7.2 thresholds and reports simulated
   availability state.
8. Routine policy-permitted memory is stored without per-item approval; the policy matrix is
   covered by tests.
9. Credentials are never stored as memory, experience or artifact text; screening is tested.
10. Sensitive categories follow the approved stricter policy.
11. Memory can be inspected, corrected, exported and deleted through IPC v2; correction preserves
    history.
12. Retrieval works with embeddings disabled and meets every §11.7.2 threshold, including historical
    task recall, artifact identification, top-result precision, vague references, temporal queries
    and latency; contradiction and cross-project gates are 100%.
13. Context assembly never exceeds the budget or provider limit; truncation is deterministic and
    manifested.
14. An approval-required task parks durably, survives restart, expires correctly and resumes only
    after a valid decision.
15. Routine R0/R1 work inside a valid grant runs without prompts; R2 requires approval; R3 is denied
    by default.
16. Installation and RIO upgrade always require explicit owner approval.
17. A changed argument hash or policy version invalidates an approval.
18. No uncertain side effect is replayed; ineligible tasks go to review.
19. Proactive events are correlated with context, deduplicated, suppressed by quiet hours/limits,
    and produce auditable notifications/follow-ups.
20. No real external event source, Windows capability, or autonomous external action is implemented.
21. Logs/audit/exports exclude secrets and raw sensitive content by default.
22. Documentation records limitations and manual verification honestly.
23. Two tasks with identical objectives and objective hashes are both stored and independently
    retrievable; the objective hash has no unique constraint.
24. Creating an experience twice for the same task (retry or post-crash recovery) yields one row and
    returns the same experience ID, **even when each retry uses a different attempt ID**, and produces
    exactly one `experience.created` audit event; retry diagnostics are separate events.
25. Intentions, external claims and model candidates are never asserted as confirmed facts; repeated
    model output alone never promotes a candidate.
26. External file deletion leaves artifact metadata intact; artifact metadata deletion leaves the
    physical file untouched; extracted text can be deleted without deleting the artifact.
27. Artifact tombstones survive hard purge and experience deletion; `PRAGMA foreign_key_check` is
    clean after every deletion path.
28. Deleting an experience does not delete an independently retained artifact; deleting a memory
    item does not delete experiences, artifacts or tasks.
29. Migration acceptance follows §19.4 on a **copy** of a real Phase 3 database, with backup integrity,
    row/state preservation, interruption recovery, rollback/restore and repeated invocation verified.
30. Derived summaries, FTS rows, embeddings and context caches are invalidated or deleted with the
    source, and retained audit metadata contains no deleted content.
31. Experience creation retried with different attempt IDs returns the same experience ID and leaves
    exactly one logical `experience.created` event; identity-mismatch auditing still works.
32. Repeating a deletion with the same operation ID yields one tombstone; repeated legitimate
    extract/delete cycles yield multiple historical tombstones without overwriting.
33. The primary backup is produced by the SQLite online backup API, reopens with
    `integrity_check=ok`, preserves schema version, row counts, task states and checkpoints, and does
    not depend on the SHM file; any stopped-host file-copy fallback passes the same checks
    independently.

### 18.5 Manual tests (owner)

- Start host on a disposable DB; create memory; inspect/correct/export/delete; restart and verify.
- Create an artifact record; simulate move/missing/modified; verify recall and status.
- Ask for a vague artifact after a restart; verify experience/artifact recall.
- Run a task with injected memory; verify retrieval and context diagnostics.
- Force an approval-required step; decide/deny/expire; restart; verify resume.
- Create a scope grant; verify R1 autonomy, expiry and revocation.
- Kill the host mid-task; restart; verify eligibility and no unsafe replay.
- Create a paused monitor with quiet hours; simulate a test event; verify correlation/inbox/dedup.
- Export memory/experience/artifact metadata; inspect for secrets; confirm deletion removes search
  results.
- Create two tasks with the same objective; confirm both experiences are listed separately.
- Simulate duplicate/crash-retried experience creation; confirm one record and stable ID.
- Delete artifact metadata while keeping the file; confirm tombstone and that the file is untouched.
- Delete an experience; confirm a separately retained artifact and its metadata remain.
- Run the §11.7 evaluation offline and review per-category results and failures.

---

## 19. Migration and backward compatibility

### 19.1 Migration framework

**PROPOSED:** versioned, forward-only migrations in `Rio.Persistence`:

```text
Read PRAGMA user_version
If > supported: refuse, do not modify
If == supported: start
If < supported: create backup, run migrations, verify, set user_version, commit
On failure: roll back, keep/restore backup, refuse start with sanitized error
```

Rules: numbered immutable migrations; no automatic downgrade; table rebuilds use create/copy/verify/
rename; never migrate an unversioned non-empty database silently (existing fail-closed behavior
kept).

### 19.2 Backward compatibility

- **Protocol:** v1 clients keep the four operations; v2 adds operations and optional fields.
- **Agent checkpoints:** add `schemaVersion`/`continuityVersion`; old snapshots load with defaults;
  unknown newer versions refused.
- **Configuration:** new sections optional with safe defaults (`Memory:Enabled=false`,
  `Experience:Enabled=false`, `Artifacts:Enabled=false`, `Approvals:Enabled=false`,
  `Proactive:Enabled=false`, embeddings disabled). No secrets.
- **Capability descriptors:** v1 descriptors remain valid; v2 fields optional with conservative
  defaults (`RestartSafe=false`, `Idempotency=none`).
- **Database:** v2 additive tables plus the `Tasks` rebuild; v1 binaries cannot read
  `awaiting_approval`, so downgrade is unsupported.

### 19.3 Data safety and backup method (revision 2.2 correction)

**Primary backup method: the SQLite online backup API.**

- The pre-migration backup must be produced through SQLite's backup API (or an equivalent documented
  online-backup mechanism), which yields a **transactionally consistent** snapshot without requiring
  independent copies of the database and sidecar files.
- Reopen the produced backup and run `PRAGMA integrity_check`. Then verify `PRAGMA user_version`,
  per-table row counts, task-state distribution and checkpoint preservation against the baseline.
- The **SHM file is not a required backup artifact** and must not be treated as one. The backup API
  handles WAL content; a copied `-shm` file is transient shared memory, not durable data.
- Do not copy an active database and its `-wal`/`-shm` sidecars independently and claim a guaranteed
  consistent backup. That is not an accepted primary method.

**Stopped-host file-copy fallback (allowed only under all of these preconditions):**

1. The RIO host is fully stopped and no process holds the database open.
2. There is no active writer, checkpoint or WAL append in progress.
3. Copy the main database file and, if present, the `-wal` file together; do **not** require or rely
   on `-shm`.
4. Reopen the copy and run `PRAGMA integrity_check`, `PRAGMA user_version`, row-count, task-state and
   checkpoint comparisons. If any check fails, discard the copy and use the online backup method.
5. The fallback is tested **independently** from the online method; it is never assumed to be
   equivalent without verification.

Other data-safety rules: do not delete user data during migration; log versions, not content;
artifact records store metadata only; migration never probes files; all migration testing uses
copies, and the live database is never modified by acceptance runs (§19.4).

### 19.4 Migration acceptance procedure on a real Phase 3 database copy (revision 2.2 correction)

The migration must be proven against a **copy** of an actual Phase 3 SQLite database, not only
synthetic fixtures. The real user database is never opened for writing and is never modified during
this proposal revision or during the test.

Procedure:

1. **Create a consistent backup without touching the source.** Use the SQLite online backup API
   against the Phase 3 database as the primary method. Record source path, file size, SHA-256,
   `PRAGMA user_version`, `PRAGMA integrity_check` and the backup timestamp. Do not assemble a backup
   by copying the live database and its sidecars independently.
2. **Work only on copies.** Every migration attempt uses a fresh copy of the verified backup; the
   source is treated as read-only evidence.
3. **Capture a baseline inventory:** per-table row counts (`Sessions`, `Tasks`, `Messages`,
   `TaskSteps`, `Checkpoints`, `StateTransitions`, `AuditEvents`), distinct task states, checkpoint
   count, step-status distribution, audit-event count, `PRAGMA foreign_key_check` and
   `integrity_check`. Store as a versioned JSON artefact without content.
4. **Verify the backup:** reopen the backup and confirm `integrity_check=ok`, the expected
   `user_version`, equal row counts, preserved task states, parseable checkpoint JSON and equal hashes
   of key columns. A backup that fails any check is unusable.
5. **Migrate the copy:** apply v1 -> v2; verify `user_version`, all baseline counts, preserved task
   states, parseable checkpoint JSON, preserved `TaskSteps`/`AuditEvents`, and `PRAGMA
   foreign_key_check` empty.
6. **Interruption and recovery:** inject a stop/exception at each migration step (before backup,
   after backup, mid-table-rebuild, before version write, after version write). Reopen and verify
   either a clean rollback or a successful restore; no partially migrated version is reported as
   ready; re-running is safe.
7. **Rollback/restore:** restore the pre-migration backup into a fresh copy and confirm the baseline
   inventory exactly; document the manual restore command.
8. **Repeated invocation:** run the migration twice on the same copy; the second run must be a
   no-op and must not duplicate rows, tombstones or version records.
9. **Existing application compatibility:** start the current application against the migrated copy;
   run the four v1 IPC operations and a get-task smoke test; confirm old checkpoints load with
   defaults and that an old binary refuses the higher `user_version` rather than corrupting data.
10. **Fallback method test:** independently exercise the stopped-host file-copy fallback (main DB plus
    `-wal` if present, no `-shm` dependency) and confirm it passes the same integrity, version, count,
    task-state and checkpoint checks. If it does not, it remains unsupported.
11. **Evidence:** record migration version, backup method, timestamps, counts, state distributions,
    check results and any differences. The report contains no task content, prompts or personal data.

| Check | Pass condition |
|---|---|
| Source untouched | SHA-256 and mtime unchanged after the whole procedure |
| Backup method | Online backup API used for the primary path; consistent snapshot produced |
| Backup integrity | Reopens, `integrity_check=ok`, expected `user_version`, counts/states/checkpoints match |
| SHM handling | `-shm` is not required for backup; active DB and sidecars are never copied independently as the primary method |
| Task/agent history | All task IDs, states and checkpoint rows preserved |
| Foreign keys | `PRAGMA foreign_key_check` returns no rows |
| Interruption | Clean rollback or verified restore at every injected point |
| Idempotency | Second migration is a no-op with unchanged counts |
| Fallback test | Stopped-host copy passes the same checks, or remains unsupported |
| Compatibility | v1 operations work; unknown newer version refused |
| Audit | Migration start/end/version logged; no content logged |

**This proposal revision does not run the procedure** and does not open the owner's database. It
defines the acceptance test that must be executed when implementation is authorized.

### 19.5 Decision record — D4-13 forward-only versioned migrations with backup

- **Why:** no migration path exists; memory/experience/artifact features need new tables and a task
  state change.
- **Alternatives:** recreate DB (data loss), ad-hoc `ALTER TABLE` (fails for CHECK changes), manual
  SQL (error-prone), drop v1 (unacceptable).
- **Advantages:** controlled, testable, recoverable.
- **Disadvantages:** migration complexity; v2 downgrade unsupported.
- **Complexity:** M–L.
- **Testing:** the §19.4 procedure on an online-backup copy of a real Phase 3 database, plus
  synthetic migration matrix, online-backup consistency and `integrity_check`, stopped-host fallback
  independently, SHM non-dependency, row counts, state/checkpoint preservation, interruption,
  idempotency, newer-version refusal, foreign-key integrity.

---

## 20. Recommended implementation order

Reorganized around the owner's priorities. Each milestone is independently reviewable,
feature-flagged, keeps the existing suite green, and has explicit interfaces, tests and acceptance
criteria. Capability descriptor changes appear only where a milestone needs them.

### M0 — Schema and migration foundations (S–M)

- Migration runner, backup/restore, schema v2 scaffolding.
- Clock/ID abstractions for deterministic tests.
- Protocol version negotiation; disabled-by-default config sections.
- **Interfaces:** migration runner, backup/verify.
- **Exit:** v1 -> v2 migration and rollback tests pass on synthetic and online-backup copies of a
  real Phase 3 database per §19.4; v1 operations unchanged.

### M1 — Memory, experience history and artifact index (L)

Split into reviewable sub-milestones:

- **M1a Memory persistence and user controls.** Tables, store, scopes, provenance, links, retention
  metadata; IPC v2 list/get/update/delete/export. No automatic extraction yet.
- **M1b Experience history.** Experience records, decisions, follow-ups, entity/artifact links;
  created at terminal task state with `task_id` idempotency; objective hash non-unique; retention and
  deletion.
- **M1c Artifact registry.** Artifact identity, locations, hash, simulated verification state,
  summaries; move/missing/modified handling; deletion semantics, tombstones and derived-data
  invalidation; extraction ports only (no real extraction, no real filesystem access).
- **M1d Capability metadata needed here.** `RestartSafe`, `Idempotency`, manifest hash, basic
  version binding.

- **Exit:** CRUD/scope/export/delete/migration tests; exactly one experience per task across retries
  with different attempt IDs and one creation audit event; identical objectives remain distinct;
  artifact move/missing/modified and vague-recall tests; multi-operation tombstone history and
  foreign-key checks; no automatic extraction or real filesystem access.

### M2 — Retrieval and context intelligence (M–L)

- Lexical/FTS, entity/alias, temporal, experience, artifact and graph retrieval; fusion ranking.
- Optional embedding port with deterministic stub; degraded mode.
- Query analyzer for time/entity/artifact/task hints.
- Context budgets, ranking, dedup, summaries and manifests; planner integration without changing the
  plan contract.
- **Exit:** §11.7.1–§11.7.3 evaluation passes all §11.7.2 thresholds without embeddings; budget/
  manifest/provider-limit tests pass; latency measured on the representative datasets.

### M3 — Task continuity and recovery (M–L)

- Continuity record, eligibility policy, startup coordinator, revalidation, reconciliation.
- Controlled `Interrupted -> Queued` for eligible tasks; manual resume operation.
- **Exit:** crash-injection matrix, completed-step reuse, no-replay tests; experience creation on
  recovery outcomes.

### M4 — Approval and permissions (M–L)

- Approval tables, durable gate, expiry, single-use decisions, revocation, audit.
- Scope grants with expiry/revocation; R0/R1 autonomy; R2 approval; R3 denial.
- Mandatory install/upgrade approval gate (no installation implementation).
- IPC v2 approval and grant operations; task parks in `awaiting_approval`.
- **Exit:** autonomy/grant/expiry/revocation/replay/restart tests; R3 denied by default.

### M5 — Proactive foundation (M–L)

- Event envelope, subscriptions, scheduler, correlation with memory/tasks/experiences/artifacts/
  obligations, importance/dedup/suppression, follow-up state, inbox sink.
- Internal timer/test source only; no real adapter; no OS notification.
- **Exit:** correlation/dedup/quiet-hours/rate-limit/follow-up/pause tests pass.

### M6 — Integration, security and acceptance (S–M)

- End-to-end integration, security review, performance, runbook, documentation, manual tests.
- **Exit:** §18.4 acceptance criteria and owner manual checks.

**OPEN:** M1b and M1c may be swapped or split further; the recommended order keeps memory/user
controls first so the data is inspectable before automation. M2 may begin with lexical/entity/
temporal only and add experience/artifact ranking incrementally.

### 20.1 Decision record — D4-14 seven-priority sequencing

- **Why:** proactive relevance depends on results, and the owner requires a usable, inspectable
  memory/artifact base before autonomy.
- **Alternatives:** proactive first; all subsystems in parallel; capability v2 first.
- **Advantages:** each milestone is useful and testable; risk is reduced; interfaces stabilize
  early.
- **Disadvantages:** proactive value arrives later.
- **Complexity:** S (planning), but requires owner approval.
- **Testing:** milestone exit criteria and feature-flag isolation.

---

## 21. Dependencies and risks

### 21.1 Dependencies

- **No new NuGet package is proposed for the core design.** Existing SQLite, Hosting, xUnit and
  `HttpClient` are sufficient.
- **FTS5:** verify in the bundled SQLite build; otherwise use the keyword fallback. No package added
  solely for FTS.
- **Embeddings:** require an approved local embedding model/provider. If unavailable, semantic
  retrieval degrades; all required scenarios still pass.
- **Encryption:** any DPAPI/SQLCipher/field-encryption option may add a package; requires approval
  and is not assumed.
- **Backup:** the SQLite online backup API is part of the existing provider and is the primary
  pre-migration method; verify it on Windows. SHM is not a required artifact; a stopped-host copy is
  a separately tested fallback only.
- **Scheduling:** `PeriodicTimer` is in the base library.
- **Notification delivery:** persistent inbox in Phase 4; OS toast/email/push deferred.
- **Document extraction:** interfaces only; no extractor package in Phase 4.

### 21.2 Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Memory/experience poisoning | Bad facts influence planning | Provenance/trust labels, review, contradictions |
| Privacy over-collection | User distrust/legal risk | Explicit retention, no transcript promotion, deletion/export |
| Artifact path trust | Wrong file reported as present | Existence state + hash verification |
| Artifact substitution | Wrong bytes returned later | Hash mismatch detection, user confirmation |
| Migration data loss | Lose tasks/memory/artifacts | Backup, transaction, verification, rollback tests |
| Approval fatigue | User auto-approves | Narrow grants, R0/R1 autonomy, clear summaries |
| Proactive noise | Notifications ignored | Dedup, quiet hours, rate limits, digest, easy disable |
| Context bloat | Slow/incorrect model calls | Budgets, ranking, summaries, manifests |
| Model quality | Poor extraction/relevance | Deterministic fallback, evaluation, user correction |
| Embedding unavailability | Weaker recall | Hybrid lexical/entity/time/experience/artifact |
| Same-user malware | Bypass local IPC | Documented limitation; no false isolation claim |
| Scope creep | Phase 4 becomes unbounded | Milestones, non-goals, owner gates |
| Task-state migration | Core table rebuild | Minimal states, backup, exhaustive tests |
| Exactly-once illusion | Duplicate external actions | Explicit uncertainty, reconciliation, no replay |
| Historical summary drift | Experience misrepresents work | Application-generated summaries, provenance, correction |

### 21.3 Hardware note

The current 4 GB VRAM / 16 GB RAM machine does not permanently constrain RIO's architecture. Phase 4
defaults should be conservative (bounded context, lexical fallback), but interfaces must not assume
this hardware. Embedding/index design remains replaceable.

---

## 22. Proposed decision register

All items below are **PROPOSED** unless marked otherwise.

| ID | Decision | Status | Complexity |
|---|---|---|---|
| D4-01 | Modular single-process extension; no microservices/vector DB | PROPOSED | S–M |
| D4-02 | SQLite memory store with optional embeddings; FTS/lexical fallback | PROPOSED | M–L |
| D4-03 | Durable experience index; `task_id` identity, idempotent creation, non-unique objective hash | PROPOSED | M |
| D4-04 | Metadata-first artifact registry; simulated Phase 4 verification; tombstone-safe deletion | PROPOSED | M |
| D4-05 | Policy-decided automatic retention; no per-item approval for routine memory | PROPOSED | M |
| D4-06 | Embedding-independent hybrid retrieval (lexical/entity/temporal/experience/artifact/graph) | PROPOSED | M–L |
| D4-07 | Context budgets and manifests | PROPOSED | M–L |
| D4-08 | Conservative resumption; never replay uncertain side effects | PROPOSED | M–L |
| D4-09 | Durable approvals plus narrow pre-authorized scopes | PROPOSED | M–L |
| D4-10 | Contextual proactive foundation with inbox-only delivery | PROPOSED | M–L |
| D4-11 | Capability descriptor v2 introduced incrementally | PROPOSED | M |
| D4-12 | Deny-by-default scopes; memory/artifact/event content untrusted | PROPOSED | S–M |
| D4-13 | Forward-only versioned migrations with backup | PROPOSED | M–L |
| D4-14 | Seven-priority implementation sequencing | PROPOSED | S |
| D4-15 | Artifact metadata durable; bytes by reference only in Phase 4 | PROPOSED | S–M |
| D4-16 | Experience metadata long-term until user deletion; shorter retention for obligations/working data | PROPOSED | S |
| D4-17 | Deletion propagation and tombstone model across all domains | PROPOSED | M |
| D4-18 | Epistemic classification with evidence-preserving promotion rules | PROPOSED | M |
| D4-19 | Numerical retrieval acceptance thresholds on a fixed golden set | PROPOSED | S–M |
| D4-20 | Migration acceptance on a copy of a real Phase 3 database | PROPOSED | S–M |
| D4-21 | Artifact verification staged: simulated in Phase 4, real locator later | PROPOSED | S |
| D4-22 | One deterministic `experience.created` event per task; distinct retry diagnostics | PROPOSED | S |
| D4-23 | Online backup API as primary pre-migration backup; SHM not required; stopped-host fallback tested separately | PROPOSED | S–M |
| D4-24 | Operation-ID tombstone idempotency; multiple historical tombstones permitted | PROPOSED | S |

### 22.1 Decision notes for revision 2.1–2.2 additions

**D4-17 Deletion propagation and tombstones**

- **Why:** deletion spans memory, experience, artifacts, text, summaries and indexes; ad-hoc cascades
  cause dangling references or content resurrection.
- **Alternatives:** rely on SQLite cascades only (insufficient across aggregates), hard-delete
  everything (loses history), keep everything (privacy failure).
- **Advantages:** explicit, testable, preserves audit without content, no dangling FKs.
- **Disadvantages:** more tables and deletion code paths; retention jobs must respect restrict links.
- **Complexity:** M. **Testing:** the §16.5 matrix, `PRAGMA foreign_key_check`, crash/retry.

**D4-18 Epistemic classification and promotion**

- **Why:** intentions, external claims and model guesses must not become confirmed facts.
- **Alternatives:** single confidence score (loses meaning), model-decided class (unsafe), no
  classification (current risk).
- **Advantages:** preserves meaning and evidence, prevents silent promotion, auditable.
- **Disadvantages:** classification effort; promotion UX.
- **Complexity:** M. **Testing:** intention-vs-fact regressions, repeated-guess non-promotion,
  conflict/unknown, evidence retention.

**D4-19 Numerical retrieval thresholds**

- **Why:** measurable acceptance is required; "OPEN" thresholds cannot gate a milestone.
- **Alternatives:** no thresholds (unverifiable), model-judged quality (not reproducible).
- **Advantages:** deterministic, reproducible, comparable across revisions.
- **Disadvantages:** synthetic corpus may not match real usage; thresholds need tuning.
- **Complexity:** S–M. **Testing:** the §11.7.1–§11.7.3 evaluation.

**D4-20 Migration acceptance on a real database copy**

- **Why:** synthetic fixtures cannot prove preservation of real Phase 3 history.
- **Alternatives:** fixtures only (insufficient), migrate the live DB (unacceptable risk).
- **Advantages:** realistic evidence, repeatable, source untouched.
- **Disadvantages:** requires a stopped host and copy handling; personal data must be protected.
- **Complexity:** S–M. **Testing:** the §19.4 procedure.

**D4-21 Simulated vs real artifact verification**

- **Why:** claiming real Windows verification without a real adapter would be false.
- **Alternatives:** implement real filesystem access now (out of scope/unsafe), no verification
  (cannot test states).
- **Advantages:** honest scope, fully testable transitions, safe future extension.
- **Disadvantages:** Phase 4 availability is simulated only.
- **Complexity:** S. **Testing:** simulated locator state machine and stage recording.

**D4-22 Experience creation audit idempotency**

- **Why:** attempt IDs differ on retry, so they cannot guarantee one creation event.
- **Alternatives:** dedupe by attempt ID (broken across retries), suppress all audit on retry (loses
  diagnostics), no dedupe (duplicate creation events).
- **Advantages:** exactly one logical creation event, retries diagnosable, identity mismatches kept.
- **Disadvantages:** requires deterministic event identity or a partial unique constraint.
- **Complexity:** S. **Testing:** retries with different attempt IDs, mismatch events.

**D4-23 Online-backup-first migration**

- **Why:** independent copying of a live DB and sidecars cannot guarantee a consistent backup.
- **Alternatives:** file copy while running (unsafe), stopped-host copy only (operational burden),
  no backup (unacceptable).
- **Advantages:** consistent snapshot, verifiable, SHM-independent, safe with WAL.
- **Disadvantages:** requires the SQLite backup API and verification step.
- **Complexity:** S–M. **Testing:** online backup integrity, fallback tested independently.

**D4-24 Operation-scoped tombstone idempotency**

- **Why:** `(artifact_id, deletion_kind)` uniqueness blocks legitimate repeated deletion operations.
- **Alternatives:** no uniqueness (retry duplicates), per-kind uniqueness (blocks history), one
  mutable tombstone (loses history).
- **Advantages:** retry-safe and history-preserving.
- **Disadvantages:** caller must supply stable operation IDs.
- **Complexity:** S. **Testing:** repeated extract/delete cycles and retry with the same operation ID.

---

## 23. Open questions for the owner

1. **Phase numbering:** renumber the roadmap to match the implemented orchestration phase, or keep
   historical labels? (D-019 remains PROPOSED.)
2. **Scope:** confirm the seven-priority sequence, or defer proactive to a later phase.
3. **Experience retention:** confirm long-term retention until user deletion (no universal expiry)
   for experience metadata, with a shorter separate period for completed/dismissed obligations.
4. **Artifact bytes:** confirm Phase 4 stores metadata by reference only. If bytes must be retained,
   where (content-addressed store, approved path, external backup)?
5. **Artifact verification:** Phase 4 uses simulated verification only; confirm. For the future real
   locator, which roots are approved and at what frequency may RIO probe?
6. **Extracted text:** may extracted document text be stored in SQLite, or only summaries? Under what
   sensitivity rules?
7. **Sensitive memory:** confirm the always-review categories (health, financial, identifiers,
   location history, private communications, biometrics).
8. **Auto-save scope:** confirm the automatic-retention matrix, especially inferred preferences.
9. **Encryption:** is OS ACL + disk encryption sufficient for Phase 4, or is field/database
   encryption required before personal memory?
10. **Embeddings:** may an embedding model be installed/used? If yes, which, and under what
    zero-cost/license/hardware constraints?
11. **Transcript retention:** retain any raw conversation beyond the current task, and for how long?
12. **Approval UX:** is typed CLI/IPC approval sufficient for Phase 4, or must a minimal desktop
    client exist before R2/R3 approvals?
13. **Scope-grant defaults:** duration, operations and roots for routine R1 grants; confirm install/
    upgrade never use grants.
14. **Windows capabilities:** confirm they remain out of Phase 4 (recommended), or approve a narrow
    read-only subset.
15. **Proactive sources:** confirm no real source adapter in Phase 4; which source is first later?
16. **Model acceptance:** what evidence is required before any model is used for memory extraction
    or relevance? One smoke test is not enough.
17. **Backup/restore:** where should pre-migration backups live, and who verifies restore?
18. **Autostart:** remain out of Phase 4? (Recommended: yes.)
19. **Multi-user/remote:** confirm single-user local only for Phase 4.
20. **Retrieval thresholds:** accept the §11.7.2 numerical targets, or adjust any category before
    implementation? They are PROPOSED, not OPEN placeholders.
21. **Epistemic policy:** confirm the class ceilings and promotion rules, especially that repeated
    model output never self-promotes and intentions never become facts.
22. **Tombstone retention:** how long may opaque artifact/experience IDs, hashes and deletion metadata
    remain after content deletion?
23. **Migration copy handling:** where may the Phase 3 database copy and migration evidence be stored,
    and who destroys them after acceptance?
24. **Physical deletion:** confirm that RIO never deletes a physical file in Phase 4 and that any later
    physical-delete capability requires separate approval.

---

## 24. Appendix A — Proposed interface sketch

Indicative only; final signatures require review.

```csharp
// Rio.Memory
public interface IMemoryStore
{
    Task<MemoryItem?> GetAsync(string memoryId, CancellationToken ct);
    Task<MemoryItem> AddAsync(NewMemoryItem item, CancellationToken ct);
    Task<MemoryItem> UpdateAsync(MemoryPatch patch, CancellationToken ct);
    Task DeleteAsync(string memoryId, DeleteMode mode, CancellationToken ct);
    Task<IReadOnlyList<MemoryItem>> ListAsync(MemoryQuery query, CancellationToken ct);
    Task AddEvidenceAsync(string memoryId, MemoryEvidence evidence, CancellationToken ct);
    Task<IReadOnlyList<MemoryEvidence>> GetEvidenceAsync(string memoryId, CancellationToken ct);
    // Application-owned promotion; model output cannot call this with itself as evidence.
    Task<MemoryItem> PromoteAsync(
        string memoryId, EpistemicClass newClass, string independentEvidenceRef,
        CancellationToken ct);
}

public interface IMemoryExtractor
{
    Task<IReadOnlyList<MemoryCandidate>> ExtractAsync(
        ExtractionInput input, CancellationToken ct);
}

public interface IMemorySearch
{
    Task<IReadOnlyList<MemoryHit>> SearchAsync(MemoryQuery query, CancellationToken ct);
}

public interface IEmbeddingProvider
{
    string ModelId { get; }
    int Dimensions { get; }
    Task<IReadOnlyList<float[]>> EmbedAsync(
        IReadOnlyList<string> texts, CancellationToken ct);
}

// Rio.Experience
public interface IExperienceStore
{
    // Idempotent for the task ID: retries with different attempt IDs return the existing record.
    Task<TaskExperience> RecordAsync(NewExperience experience, CancellationToken ct);
    Task<TaskExperience?> GetAsync(string experienceId, CancellationToken ct);
    Task<TaskExperience?> GetByTaskAsync(string taskId, CancellationToken ct);
    Task<IReadOnlyList<TaskExperience>> SearchAsync(
        ExperienceQuery query, CancellationToken ct);
    // Candidate/dedup suggestions only; identical objective hashes are not merged.
    Task<IReadOnlyList<TaskExperience>> FindSimilarAsync(
        string objectiveHash, ExperienceQuery query, CancellationToken ct);
    Task AddFollowUpAsync(string experienceId, NewFollowUp followUp, CancellationToken ct);
    Task DeleteAsync(string experienceId, DeleteMode mode, CancellationToken ct);
}

// Rio.Artifacts
public enum ArtifactDeleteMode
{
    RedactMetadata,
    DeleteExtractedText,
    DeleteMetadata,   // soft delete + tombstone; physical file untouched
    PurgeMetadata     // hard purge after confirmation; tombstone survives
}

public interface IArtifactStore
{
    Task<Artifact> RegisterAsync(NewArtifact artifact, CancellationToken ct);
    Task<Artifact?> GetAsync(string artifactId, CancellationToken ct);
    Task<IReadOnlyList<Artifact>> SearchAsync(ArtifactQuery query, CancellationToken ct);
    Task<ArtifactVerification> VerifyAsync(string artifactId, CancellationToken ct);
    // operationId is a stable idempotency key; retries reuse it, separate operations get new IDs.
    Task DeleteAsync(
        string artifactId, ArtifactDeleteMode mode, string operationId, CancellationToken ct);
    Task<IReadOnlyList<ArtifactTombstone>> ListTombstonesAsync(
        string artifactId, CancellationToken ct);
}

public interface IArtifactLocator
{
    VerificationStage Stage { get; }   // simulated in Phase 4; real only after approval
    Task<ArtifactProbe> ProbeAsync(ArtifactLocation location, CancellationToken ct);
    Task<IReadOnlyList<ArtifactLocation>> FindByHashAsync(
        string hash, ScopeRef scope, CancellationToken ct);
}

public interface IDocumentExtractor
{
    string ExtractorId { get; }
    IReadOnlySet<string> SupportedMimeTypes { get; }
    Task<ExtractedDocument> ExtractAsync(ArtifactLocation location, CancellationToken ct);
}

// Rio.Context
public interface IContextAssembler
{
    Task<AssembledContext> AssembleAsync(ContextRequest request, CancellationToken ct);
}

public interface ITokenEstimator
{
    int Estimate(string text);
}

// Rio.Approvals
public interface IApprovalStore
{
    Task<ApprovalRequest> CreateAsync(NewApproval request, CancellationToken ct);
    Task<ApprovalDecision?> DecideAsync(
        string approvalId, ApprovalChoice choice, string actor, CancellationToken ct);
    Task<ApprovalRequest?> GetAsync(string approvalId, CancellationToken ct);
    Task<IReadOnlyList<ApprovalRequest>> ListPendingAsync(CancellationToken ct);
}

public interface IScopeGrantStore
{
    Task<ScopeGrant> CreateAsync(NewScopeGrant grant, CancellationToken ct);
    Task RevokeAsync(string grantId, string reason, CancellationToken ct);
    Task<bool> IsCoveredAsync(PermissionRequest request, CancellationToken ct);
}

// Rio.Proactive
public interface IEventSource
{
    string SourceKind { get; }
    IAsyncEnumerable<SourceEvent> ReadAsync(
        EventSubscription subscription, CancellationToken ct);
}

public interface INotificationSink
{
    Task<DeliveryResult> DeliverAsync(Notification notification, CancellationToken ct);
}
```

---

## 25. Appendix B — Proposed IPC v2 operations (additive)

| Operation | Purpose | Notes |
|---|---|---|
| `health` | unchanged | v1 compatible |
| `submit-text` | unchanged | v1 compatible |
| `get-task` | unchanged | add optional continuity/approval summary fields |
| `cancel-task` | unchanged | v1 compatible |
| `approval-list` | list pending approvals | v2 |
| `approval-decide` | approve/deny/revoke | bound to approval ID + nonce |
| `grant-list` / `grant-create` / `grant-revoke` | manage scope grants | owner only |
| `memory-list` | query memory | scope/category/time/status filters |
| `memory-get` | read one memory | includes provenance |
| `memory-update` | correct/supersede | expected version |
| `memory-confirm` | promote candidate/intention via owner evidence | application-owned promotion |
| `memory-delete` | delete | content + indexes + evidence |
| `memory-export` | export | bounded, audited |
| `experience-list` | query task history | date/entity/outcome filters |
| `experience-get` | one experience | includes decisions/follow-ups |
| `experience-delete` | delete one experience | artifacts retained; tombstone |
| `artifact-list` | query artifacts | name/type/project/date/entity |
| `artifact-get` | one artifact | includes locations, existence, hash |
| `artifact-verify` | simulated probe | Phase 4 only; reports stage |
| `artifact-delete` | redact/delete metadata or text | mode + stable operation ID; physical file untouched |
| `artifact-tombstone` | list deletion tombstones | history, no content |
| `monitor-list` | list subscriptions | v2 |
| `monitor-pause` / `monitor-resume` | control | v2 |
| `monitor-delete` | remove | v2 |
| `followup-list` / `followup-update` | obligations | v2 |
| `task-resume` | manual eligible resume | v2, explicit |

Constraints: strict DTOs, no client-supplied authorization, bounded payloads, current-user pipe,
deadlines, sanitized errors. New operations require protocol version 2; v1 clients never see them.

---

## 26. Appendix C — Acceptance traceability

| Requirement | Proposal section |
|---|---|
| REQ-MEM-001–007 | §7, §10, §11, §16 |
| REQ-AGT-005/007 | §12, §17 |
| REQ-TOL-003/005/006/008 | §13, §15 |
| REQ-PRX-001–005 | §14 |
| REQ-INT-003 | §11, §13, §14 |
| SEC-001/002, PRIV-001 | §13, §16 |
| REL-001, OBS-001 | §17, §18 |
| MAINT-001, TEST-001 | §6, §18 |
| COST-001 | §21 |
| PORT-001 | §6, §11 |
| Experience/history requirement | §8, §18.3 |
| Experience identity/idempotency | §8.3.1, §18.3 (H11/H12), §18.4 |
| Artifact requirement | §9, §18.3 |
| Artifact deletion/tombstones | §9.4.1, §9.4.2, §16.5, §18.3 (H15/H16) |
| Artifact verification staging | §9.6, §18.4 |
| Epistemic classification | §10.2, §18.3 (H13/H14) |
| Retrieval thresholds | §11.7.2, §18.4 |
| Migration acceptance | §19.4, §18.4 |
| Deletion propagation | §16.5, §18.4 |
| Autonomous operation | §10, §13 |
| Embedding-independent recall | §11.7, §18.4 |

---

**End of proposal.**
This document is a recommendation only. No Phase 4 implementation, dependency, schema, configuration
or system change is authorized by it. Owner approval is required before any milestone starts.
