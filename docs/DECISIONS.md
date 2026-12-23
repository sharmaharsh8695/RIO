# RIO — Architecture Decision Record Index

Record approved decisions here. Proposed decisions must be labelled **PROPOSED** and must not be treated as approved.

## D-001 — Greenfield restart

- Status: APPROVED
- Date: 2026-12-08
- Decision: Start RIO in a new repository. Do not assume previous RIO code is reusable.
- Rationale: Establish a controlled, documented foundation.
- Consequence: Initial work focuses on documentation and environment discovery, not feature implementation.

## D-002 — Zero-cost target

- Status: APPROVED
- Date: 2026-12-08
- Decision: Target ₹0 software and model usage cost.
- Rationale: Project owner's explicit constraint.
- Consequence: Verify licenses, local hardware feasibility, and free-tier limits. Do not silently add paid services.

## D-003 — Windows-first development, future multi-device design

- Status: APPROVED
- Date: 2026-12-08
- Decision: Begin development on Windows 11 while keeping future Android and secure remote access in mind.
- Rationale: Owner's current primary development environment is Windows; phone access is a future goal.
- Consequence: Do not implement Android or remote access in the initial discovery phase.

## D-004 — Architecture and scope authority

- Status: APPROVED
- Date: 2026-12-08
- Decision: The project owner approves product/security decisions; the architecture partner defines phase specifications; coding agents implement only approved scope.
- Rationale: Avoid uncontrolled scope expansion and architecture drift.
- Consequence: Coding agents must report recommendations separately and must not silently change approved design.

## D-005 — Ollama environment audit before model selection

- Status: APPROVED
- Date: 2026-12-08
- Decision: Audit the existing Ollama installation and available hardware before selecting or downloading a model.
- Rationale: Model choice must reflect actual resources and avoid unnecessary downloads.
- Consequence: First coding-agent task is read-only environment discovery.

## D-006 — Initial model candidate: Qwen3.5 4B through Ollama

- Status: APPROVED (candidate designation only; exact artifact verification pending)
- Date: 2026-12-08
- Context: Phase 0 task specifies Qwen3.5 4B as the initial local model.
- Decision: Use the owner's existing Ollama installation and designated Qwen3.5 4B model as the first integration target. Do not download or pull it.
- Alternatives considered: Other local models or a hosted provider. Deferred because this phase explicitly designates Qwen3.5 4B and cost/local-first constraints favor the local candidate.
- Rationale/trade-offs: Provides a concrete adapter target; 4 GB VRAM and 16 GB RAM make performance and offload uncertain.
- Consequences: Before integration, verify exact Ollama model tag/digest, quantization, license, endpoint and measured workload. Candidate designation does not claim hardware fit or authorize downloads.

## D-007 — Modular single-process runtime

- Status: PROPOSED
- Date: 2026-12-08
- Context: RIO must continue independently of an interaction client and preserve task state.
- Decision: Phase 1 uses one unprivileged per-user host process with cohesive internal modules; do not use microservices or a privileged Windows service. This does not preclude later separately executed capability workers behind a versioned interface.
- Alternatives considered: Desktop application as host; Windows service; separate services/processes. Rejected initially because they couple identity to UI or add privilege/operational complexity.
- Rationale/trade-offs: Simple lifecycle and local state while preserving client independence; a single process crash affects all modules.
- Consequences: Durable checkpoints and restart classification are required. Split processes only for demonstrated need.

## D-008 — .NET host technology

- Status: APPROVED
- Date: 2026-12-08
- Context: Select a Windows-compatible runtime for a persistent per-user agent.
- Decision: The primary runtime uses C# and .NET 10 LTS with .NET Generic Host for the persistent per-user process. Python is not part of the initial runtime; no hybrid runtime is introduced.
- Alternatives considered: Python as primary runtime (AI ecosystem, but less direct alignment with the selected Windows host); Node.js/TypeScript (viable, but not selected); Rust (strong control, greater implementation complexity).
- Rationale/trade-offs: Strong async, dependency injection, typed contracts and Windows integration in the primary runtime. Specialized workers in other languages remain possible later behind explicit, versioned process interfaces.
- Consequences: Verify installed SDK, support, package versions and licenses before implementation. This decision is not permission to install dependencies.

## D-009 — Local state database

- Status: PROPOSED
- Date: 2026-12-08
- Context: Persist tasks, checkpoints, memory metadata and audit locally without a separate service.
- Decision: SQLite via Microsoft.Data.Sqlite in a per-user private data directory.
- Alternatives considered: JSON files, other embedded storage, PostgreSQL/server DB, cloud database.
- Rationale/trade-offs: Transactions and migrations without another daemon; requires careful schema, ACL, backup and retention design.
- Consequences: No vector database or cloud sync in Phase 1; package/storage policy need approval.

## D-010 — Local client/runtime transport

- Status: PROPOSED
- Date: 2026-12-08
- Context: Interaction must be replaceable and must not own runtime identity.
- Decision: Windows named pipes with current-user ACL for initial local IPC.
- Alternatives considered: Loopback HTTP and shared files.
- Rationale/trade-offs: Local-only transport without a listening TCP port; Windows-specific, so future remote/cross-platform transport may differ.
- Consequences: Strict versioned schema, size limits, authorization and lifecycle tests required.

## D-011 — Optional Windows login/restart behavior

- Status: PROPOSED
- Date: 2026-12-08
- Context: RIO should optionally persist after login and recover from host crashes.
- Decision: If approved later, use per-user non-elevated Task Scheduler logon task with bounded restart behavior; no Windows service. Keep disabled unless opted in.
- Alternatives considered: Startup-folder shortcut (simpler, weaker recovery), Windows service (unnecessary privilege/complexity).
- Rationale/trade-offs: OS-managed restart is simpler than a self-supervisor; availability is limited to logged-in user/session and configuration must be transparent.
- Consequences: Do not configure in Phase 1; exact trigger/retry/disable controls require explicit approval.

## D-012 — No interface-centric runtime

- Status: PROPOSED
- Date: 2026-12-08
- Context: Product identity requires RIO to exist independently of chat or voice.
- Decision: Phase 1 host has a minimal protocol/client for testing but no UI framework requirement; future WPF or other clients run separately.
- Alternatives considered: Desktop GUI as process host, web app as product, embedded chat UI.
- Rationale/trade-offs: Keeps interface replaceable and preserves host identity; a separate client is needed for routine interaction later.
- Consequences: UI/voice selection deferred; no web server in Phase 1.

## D-013 — Explicit-source proactivity

- Status: PROPOSED
- Date: 2026-12-08
- Context: Proactivity is foundational but continuous broad monitoring violates privacy and least privilege.
- Decision: Build a source-agnostic event pipeline; subscribe only to explicit, user-configured, scoped sources. No default OS/account monitors.
- Alternatives considered: Observe all applications/system events continuously; rejected as overbroad and difficult to authorize.
- Rationale/trade-offs: Preserves proactive behavior with user control; integrations arrive in later scoped phases.
- Consequences: Deduplication, quiet hours, prioritization, limits and approval are architectural requirements; source adapters need separate approval.

## D-014 — Phase 1 boundary

- Status: PROPOSED
- Date: 2026-12-08
- Context: Establish persistence and model integration without exposing unsafe capabilities.
- Decision: Phase 1 builds per-user host, local IPC, developer-only CLI test client, durable task state and Ollama adapter; no side-effecting tools, startup task, automatic task resumption, graphical UI, voice or external monitoring.
- Alternatives considered: Build broad tool access and interface immediately; rejected because policy, approval and recovery need foundational tests first.
- Rationale/trade-offs: Delivers runtime foundation while limiting blast radius; does not yet deliver full proactive capability.
- Consequences: Implement only after approval of `docs/architecture/PHASE_1_SPECIFICATION.md`.

## D-016 — Developer-only CLI test client

- Status: APPROVED
- Date: 2026-12-08
- Context: Phase 1 needs a practical way to exercise and diagnose the independently running host without making an interface the runtime.
- Decision: Include a developer-only CLI that uses the runtime's current-user named-pipe IPC for health, text submission, task status retrieval and cancellation. It must show useful connection/request errors and cannot call the model provider or bypass runtime policy.
- Alternatives considered: Direct HTTP/model requests (bypasses runtime boundaries), graphical client (outside scope), no client (weak manual validation).
- Rationale/trade-offs: Enables repeatable diagnostics while keeping runtime authority and policy centralized; this CLI is not RIO's final user interface.
- Consequences: No GUI. CLI is included in the Phase 1 project structure and acceptance criteria.

## D-017 — Future out-of-process capability workers

- Status: APPROVED (architectural boundary; no worker implementation authorized)
- Date: 2026-12-08
- Context: Future capabilities may need language-specific dependencies or isolation without turning the initial runtime into a hybrid stack.
- Decision: Future capability implementations may run in separate processes/specialized workers, potentially using Python or another language, only through an explicitly defined, versioned and validated interface. The RIO runtime retains validation, permissions, approvals, execution policy, audit logging and verification.
- Alternatives considered: Load arbitrary plugins into the runtime; let workers own policy/permissions; introduce a generic plugin marketplace.
- Rationale/trade-offs: Allows selective language/runtime use while preserving a single trusted policy authority; process separation alone is not a sandbox.
- Consequences: No arbitrary plugin loading, automatic code execution, Python worker or marketplace in Phase 1. Each worker requires a later reviewed design, tests and explicit registration.

## D-015 — Voice and desktop client evaluation deferred

- Status: PROPOSED
- Date: 2026-12-08
- Context: RIO should support voice and useful interaction clients, but interfaces must remain separate from its runtime and the hardware is constrained.
- Decision: Do not add UI or voice dependencies in Phase 1. Evaluate WPF as a future native Windows client; evaluate Windows speech APIs first for voice, with local recognition/synthesis alternatives only after measured quality, resource, offline and license review.
- Alternatives considered: Browser-hosted interface, cross-platform desktop wrapper, always-on microphone/wake word, local speech packages immediately.
- Rationale/trade-offs: Prevents interface choice from becoming runtime identity and avoids premature resource/privacy commitments; postpones user-facing interaction decisions.
- Consequences: No GUI, voice, wake-word, microphone access or related dependency until a separate approved phase.

## D-018 — Phase 3 agent orchestration implementation

- Status: APPROVED (implementation within the Phase 3 master prompt)
- Date: 2026-12-09
- Context: Phase 1 shipped a durable task host and an informational plan proposal but no capability registry, execution, policy, approval, verification or durable step execution. Phase 3 must add a real agent loop while keeping the model replaceable and the runtime authoritative.
- Decision:
  - Add `Rio.Agent` as a provider-neutral orchestration library and `Rio.Capabilities.Sandbox` as a reviewed in-memory capability pack; do not put SQLite, HTTP or OS dependencies in `Rio.Agent`.
  - Introduce a new strict `action_plan` contract with exact fields, bounded size/depth, per-capability argument schemas, deterministic policy, approval ports, intent-before-side-effect, bounded retries, verification and structured reports. Keep Phase 1 `plan_proposal` and `ReasoningService` unchanged.
  - Reuse SQLite schema v1: the agent snapshot lives in `Checkpoints`, step statuses in `TaskSteps`, and audit events in `AuditEvents`. Do not bump `PRAGMA user_version`. Preserve the agent snapshot when a task completes or is classified as interrupted.
  - Register `AgentTaskWorker` only when `Agent:Enabled=true`; otherwise retain the Phase 1 `TaskWorker`. Default `AllowPrivilegedDestructive=false`; the default `NoApprovalGate` returns `NotProvided`.
  - Persist `result_json` for failed as well as succeeded tasks so structured agent reports remain retrievable. Canceled tasks keep no result.
  - Do not add dynamic replanning, model-visible tool outputs, approval/resume IPC, production filesystem/email adapters, arbitrary shell execution or schema changes in this phase.
- Alternatives considered: a new agent SQLite table and schema bump (rejected: unnecessary migration risk for this phase); reusing Phase 1 `plan_proposal` (rejected: informational, not an executable contract); enabling agent mode by default (rejected: changes Phase 1 behavior and is not owner-authorized); implementing approval over IPC now (deferred: needs a separately approved protocol and UI).
- Rationale/trade-offs: Keeps the trusted runtime small and testable, preserves Phase 1 compatibility, and makes model-vs-runtime failures distinguishable. The cost is that approval-blocked work cannot be resumed yet and agent state is not independently queryable in a dedicated table.
- Consequences: Agent mode is opt-in and not production-enabled. Approval-required work ends as a failed task with a report. Interrupted agent work is not automatically resumed. No production model is selected; Qwen3.5 4B remains provisional and Granite remains an alternative.

## D-019 — Phase 4 sequencing and prerequisites (superseded)

- Status: SUPERSEDED by D-020
- Date: 2026-12-11
- Context: The implemented Phase 3 orchestration foundation is complete subject to documented limitations. The roadmap's memory/continuity theme is unstarted, and Phase 4 proactive relevance depends on durable context and an approval/resume path.
- Decision: Do not start Phase 4 implementation until the owner approves a Phase 4 specification that resolves whether memory/continuity precedes the proactive engine. In parallel, define the approval/resume contract and the read-only capability boundary.
- Alternatives considered: Implement the proactive engine immediately on sandbox capabilities (rejected for now: no approval/resume path and no durable memory); jump directly to real Windows capabilities (rejected: needs approved adapters and a model acceptance decision).
- Rationale/trade-offs: Avoids building monitors whose relevance and actions cannot be grounded or approved safely; defers user-visible proactivity until its prerequisites exist.
- Consequences: No Phase 4 code, event adapters, real capabilities or system changes are authorized by this proposal. Owner approval is required before implementation.
- Supersession note (2026-12-12): The sequencing question is resolved by D-020 and `docs/architecture/PHASE_4_SPECIFICATION.md`. The implementation gate in this decision remains in force: no Phase 4 code may start without milestone approval, beginning with M0.

## D-020 — Phase 4 architecture lock

- Status: APPROVED (architecture locked; implementation not authorized)
- Date: 2026-12-12
- Context: The reviewed Phase 4 proposal revision 2.2 resolved the owner's open architecture questions across memory, experience, artifacts, retrieval, continuity, approvals and proactive foundations. The owner requested a definitive specification that carries those requirements forward without another proposal cycle. Implementation has not started and no code, schema, database or system change is authorized.
- Decision: Adopt `docs/architecture/PHASE_4_SPECIFICATION.md` revision 1.0 as the authoritative Phase 4 implementation contract, with the following locked architecture:
  - Modular single-process extension; no microservices, broker or hosted vector database. Minimal approved dependencies only.
  - Memory carries explicit evidence and seven epistemic classes (confirmed user fact, user intention, user preference, verified task outcome, external claim, model-inferred candidate, unknown/conflicting). Model inference never promotes itself; promotion requires independent application-verified evidence.
  - `task_id` is the identity of one experience. Creation is idempotent across retries, including retries with different attempt IDs, and produces exactly one logical `experience.created` audit event. `objective_hash` is non-unique advice and never merges or suppresses an experience.
  - Experience metadata is retained long-term until user deletion; follow-up obligations and transient working data have shorter retention.
  - Artifacts are metadata-first. A stored path is a hint, not proof of existence. Phase 4 uses simulated verification only. Metadata deletion never deletes a physical file, and physical deletion is deferred.
  - Tombstone idempotency uses a stable deletion `operation_id`; repeated legitimate operations create historical tombstones rather than overwriting.
  - Deletion propagates across dependent records, indexes, cached context and derived summaries in every domain, with no dangling foreign keys and no retrievable deleted content. Deletion audit metadata is minimal, content-free and retained only for a bounded period.
  - Retrieval works without embeddings; embeddings are optional ranking enhancement only, never a required path.
  - Continuity never replays an uncertain side effect. Consequential actions require explicit, argument-bound, single-use and expiring approval; the model never authorizes, approves or grants scope.
  - Migration and backup are verified before any existing database is changed. SQLite's online backup API is the primary consistent-backup method; the backup is reopened and checked with `PRAGMA integrity_check` plus version, row-count, task-state and checkpoint checks. SHM is not a required backup artifact.
  - No real Windows control, physical file deletion, external monitoring, autostart, remote access or unrestricted desktop automation in Phase 4.
  - Milestone order is fixed: M0 database and migration foundation; M1 memory, experience and artifact foundations; M2 retrieval and context; M3 continuity and recovery; M4 approval and capability scopes; M5 proactive-event foundation; M6 integration, verification and hardening.
- Open but non-blocking: encryption baseline, final sensitive-category list, production embedding model, extraction limits, approval UX, grant/approval durations, backup location, tombstone purge automation, roadmap renumbering, single-user scope confirmation, production model acceptance and the real artifact locator are recorded as owner-confirmable or deferred in specification §2.3 and §21. They do not reopen this lock.
- Alternatives considered: implement the proactive engine before memory/continuity (rejected: no grounded context or approval path); split Phase 4 into separate per-domain specification cycles (rejected: the reviewed proposal already contains the design); treat the proposal's open questions as approved (rejected: unresolved owner choices are not consent).
- Rationale/trade-offs: One locked, traceable contract prevents implementation drift and repeated re-litigation of settled decisions, while feature flags and per-milestone approval keep risk bounded. The cost is slower scope expansion: changing a locked decision now requires an owner amendment and a specification revision.
- Consequences: `docs/architecture/PHASE_4_ARCHITECTURE_PROPOSAL.md` is superseded and historical. No implementation may begin until M0 is separately approved. A deviation from a locked decision fails review rather than creating a new open question.

## D-021 - Phase 4 M1a memory implementation details

- Status: APPROVED (implementation decisions within the locked M1a scope)
- Date: 2026-12-13
- Context: M1a was authorized as durable memory persistence, evidence/provenance, epistemic classification, scopes, retention metadata, user CRUD/export and IPC v2 memory operations. The Phase 4 specification has no `memory-create` operation, the immutable v2 schema has no memory version column and no memory tombstone table, and retrieval/ranking belongs to M2.
- Decision:
  - Creation is application-owned through `IMemoryStore.AddAsync`; no `memory-create` IPC operation is added.
  - The SHA-256 `content_hash` is the optimistic-concurrency token for `memory-update`; a correction that does not change content is rejected. Corrections cannot change the epistemic class.
  - Promotion uses `memory-confirm` (explicit owner confirmation with trusted evidence) or application-owned `PromoteAsync` with an existing independent trusted evidence row. Model-inferred candidates never self-promote.
  - Deletion idempotency uses `AuditEvents.event_key = memory.delete:{operationId}` because v2 has no memory tombstone table; audit details remain content-free.
  - Protocol is v2 with `MinSupportedVersion=1`. v1 keeps exactly the four original operations and never sees memory operations; v2 memory operations are advertised only when `Memory:Enabled=true`. Responses echo the supported request version.
  - Soft deletion scrubs content/metadata, removes dependent evidence/links/entity joins/conflicts/embeddings/FTS rows and flags `derived_from` dependents stale. Hard deletion removes the row and cascades.
  - Export is JSON-only, bounded, confined to the owner-approved export root, never overwrites and writes a content-free audit event.
- Alternatives considered: adding `memory-create` to IPC (rejected: not in the approved operation table); adding a schema column or migration for a version token (rejected: schema v2 is immutable and the content hash is sufficient); storing deleted memory tombstones in a new table (rejected: no v2 table and no approved migration); implementing lexical/vector retrieval in M1a (rejected: M2 scope).
- Rationale/trade-offs: Keeps M1a within the locked schema and operation table while making concurrency, promotion and deletion deterministic. The cost is that user-facing memory creation, conflict resolution and retrieval await later approved milestones.
- Consequences: No schema change. A future creation/conflict-resolution IPC surface requires explicit owner approval. Deletion guarantees content non-retrievability for memory tables and derived indexes present in v2; generated experience/context data must add its own propagation in later milestones.

## D-022 - Phase 4 M1b Stage 4 IPC design decisions

- Status: APPROVED (Stage 4 design decisions; implementation not yet authorized)
- Date: 2026-12-20
- Context: The M1b Stage 4 design had to expose bounded user controls over experience history while staying inside immutable schema v2. Open design questions included the missing §15.2 correction operation, §7.5 correction semantics, the response ceiling versus detail payloads, follow-up transition/actor semantics, configured-scope behavior, and deleted/out-of-scope access.
- Decision:
  - Approve `experience-correct` as an additive IPC v2 operation based on Phase 4 §7.5. The final Stage 4 operation list is `experience-list`, `experience-get`, `experience-delete`, `followup-list`, `followup-update`, and `experience-correct`.
  - Correction is schema-v2-compatible in-place only, with no schema migration and no historical version table. It may change only `executionSummary`, `outcomeSummary`, `decisionSummary` and the derived `contentHash`; it preserves all other fields including objective/objectiveHash, identity/scope/session, all timestamps, outcome, importance/sensitivity, retentionClass, sourceTrust/policyVersion, status, children, `lastVerifiedUtc` and `derivedStale`. A user correction is not verification. Optimistic concurrency uses the existing content-hash algorithm and `expectedContentHash`; correction audit remains content-free and records operation identity, hashes, changed field names and reason code.
  - `experience-get` uses sectioned retrieval under the same operation name. One exact section is requested per call from `overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`. Child sections default to 50 and maximum 200 with deterministic ordering; continuation tokens are bound to scope, experienceId and section; responses are byte-budgeted using actual serialized size with no silent truncation; a single item or non-child section that cannot fit returns sanitized `result_too_large`.
  - Follow-up transitions are approved as: `open -> accepted|dismissed|completed`, `suggested -> accepted|dismissed`, `accepted -> completed|dismissed`, and terminal states have no outgoing transitions. Same-state edits are allowed only for non-terminal states and only when at least one editable field (`text`, `dueUtc`, `priority`) changes. Immutable fields are `followUpId`, `experienceId`, `scopeId`, `sourceKind`, `sourceRef` and `createdUtc`. `expired` is system-owned and not IPC-settable. `decidedBy` is not client-controlled; the runtime assigns the existing schema-compatible owner-originated actor marker `"owner"` on transitions to `accepted`, `dismissed` or `completed` and preserves it on same-state edits.
  - Request scope mismatch with configured `Experience:ScopeId` returns `scope_denied` before store access. Deleted, unknown or another-scope experience access returns `not_found`; replaying the same successful delete operation ID and parameters returns the recorded idempotent result; existing deletion, artifact retention and source-deletion propagation semantics are preserved.
  - The follow-up optimistic-concurrency `version` token is opaque and server-computed as SHA-256 over a canonical deterministic length-prefixed encoding; clients must not interpret its internal structure.
- Alternatives considered: naming the operation `experience-update` (rejected: `experience-correct` matches §7.5); adding a schema version/history table or migration (rejected: immutable schema v2 and no retrievable-text requirement); unsectioned `experience-get` with truncation flags or a larger response ceiling (rejected: silent truncation is unsafe and the ceiling is unchanged); accepting client-supplied `decidedBy` or an actor field (rejected: actor provenance is runtime-assigned); reopening terminal follow-ups or allowing IPC-set `expired` (rejected: transitions remain explicit and system state stays system-owned); returning a tombstone view for deleted experiences (rejected: deleted access returns `not_found`).
- Rationale/trade-offs: Keeps Stage 4 within immutable schema v2 and the existing response ceiling, makes authorization and actor provenance runtime-owned, and gives deterministic bounded retrieval. Prior summary text is not retrievable after correction because audit is content-free, and clients must issue per-section calls for detail views.
- Consequences: The Stage 4 design specification is finalized with owner-approved decisions in `docs/architecture/PHASE_4_M1B_STAGE_4_SPECIFICATION.md`. No source, protocol, schema, migration, test or runtime change is authorized until a separate Stage 4 implementation master prompt. Remaining implementation details do not reopen these decisions.

## How to add a decision

For each decision include:
- ID and date.
- Status: PROPOSED / APPROVED / SUPERSEDED.
- Context/problem.
- Decision.
- Alternatives considered.
- Rationale and trade-offs.
- Consequences.
