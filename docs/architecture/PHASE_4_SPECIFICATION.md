# RIO — Phase 4 Specification (Locked)

**Status:** LOCKED SPECIFICATION — architecture locked for implementation planning; implementation is
not authorized by this document.
**Revision:** 1.0
**Date:** 2026-12-12
**Supersedes:** `docs/architecture/PHASE_4_ARCHITECTURE_PROPOSAL.md` revision 2.2 (historical design
material; not authoritative).
**Authority:** the owner-approved Phase 4 decisions listed in §2 and the reviewed proposal. This
document is the definitive Phase 4 implementation contract.

This specification converts the reviewed Phase 4 architecture proposal into an implementation-ready
contract. It does not authorize code, schema, dependency, configuration, database, or system changes.
Each milestone in §16 requires separate owner approval before implementation begins, starting with
M0. No live database migration is authorized by this document.

Normative terms:

- **MUST / MUST NOT** — required for acceptance; a deviation fails the milestone.
- **SHOULD** — expected unless a documented, owner-approved reason exists.
- **MAY** — optional, within the stated boundary.
- **LOCKED** — the decision is settled; reopening requires an explicit owner amendment.
- **DEFERRED** — explicitly outside Phase 4.
- **OWNER-CONFIRMABLE** — a parameter with a safe Phase 4 default; the owner may adjust it without
  reopening the architecture.

---

## 1. Purpose and scope

### 1.1 Purpose

Phase 4 establishes the durable foundations RIO needs to remember, explain, retrieve, resume and
safely act on prior work:

- Durable memory with evidence and epistemic classification.
- Task experience and history.
- Artifact metadata, provenance and lifecycle tracking.
- Reliable retrieval and context construction that works without embeddings.
- Task continuity and safe recovery foundations.
- Explicit approvals and capability scopes.
- A controlled proactive-event foundation.

RIO remains a local-first, persistent, background-capable personal agent. Its runtime is the system;
CLI, desktop, voice, Android and remote clients are interfaces, not the identity of the system.

### 1.2 In scope

1. **Schema v2 and migration foundation** — forward-only migrations, online backup and verification,
   controlled `Tasks` rebuild, and all Phase 4 tables created in one immutable v2 migration.
2. **Memory domain** — scopes, items, evidence, epistemic classes, confidence, validity, links,
   conflicts, retention metadata and user controls.
3. **Experience domain** — one durable record per task, deterministic audit identity, idempotent
   creation, decisions, follow-ups, entity/artifact links and long-term retention.
4. **Artifact registry** — metadata-only identity, locations, hash, provenance, simulated
   verification state, extracted-text ports, summaries, deletion modes and tombstones.
5. **Automatic retention and epistemic policy** — deterministic application-owned rules; no
   per-item approval for routine memory; credentials never stored.
6. **Retrieval and context assembly** — lexical, entity, temporal, experience, artifact and graph
   retrieval, optional embeddings, fusion ranking, budgets, manifests and numerical acceptance.
7. **Task continuity and recovery** — continuity record, resume eligibility, revalidation,
   reconciliation, manual resume and no replay of uncertain side effects.
8. **Approval and capability scopes** — durable approval requests, single-use decisions, expiry,
   revocation, narrow expiring grants, R0/R1 autonomy, R2 approval and R3 denial.
9. **Proactive-event foundation** — explicit subscriptions, event envelope, contextual correlation,
   deduplication, quiet hours, rate limits, notification inbox and follow-up state.
10. **Capability descriptor v2** — scopes, version/deprecation, idempotency, restart safety,
    prerequisites, reconciliation and health, introduced only where a milestone needs them.
11. **IPC v2 and interfaces** — additive operations for memory, experience, artifacts, approvals,
    monitors, follow-ups and manual resume; v1 operations remain compatible.
12. **Documentation, evaluation harnesses and acceptance evidence.**

### 1.3 Out of scope (DEFERRED)

- Real Windows filesystem, process, registry, service, network or input-simulation capabilities.
- Physical deletion of any user file by RIO.
- Real external event sources: email, calendar, browser, filesystem watchers, microphone, camera.
- Autonomous external actions, self-installation, arbitrary plugin loading or code execution.
- Production model selection, model downloads, embedding-model installation.
- Desktop or voice UI; Android; secure remote access.
- Cloud sync, hosted vector database, paid services.
- Windows autostart, service, elevation or security-configuration changes.
- Copying arbitrary file bytes into a RIO-managed content store.
- Real document extraction (only the `IDocumentExtractor` port and test doubles).
- Real artifact-location probing (only `SimulatedArtifactLocator`).

### 1.4 Milestone order

The locked implementation order is:

1. **M0** — Database and migration foundation.
2. **M1** — Memory, experience and artifact foundations.
3. **M2** — Retrieval and context construction.
4. **M3** — Task continuity and recovery.
5. **M4** — Approval and capability-scope foundations.
6. **M5** — Proactive-event foundation.
7. **M6** — Integration, verification and hardening.

Dependencies, scope, out-of-scope items, tests and exit criteria for each milestone are normative in
§16. The order MUST NOT be reordered without an owner amendment.

### 1.5 Relationship to the proposal

`docs/architecture/PHASE_4_ARCHITECTURE_PROPOSAL.md` revision 2.2 is **SUPERSEDED** and retained as
historical design material. Where the proposal and this specification differ, this specification is
authoritative. The proposal's rationale, alternatives and risk analysis remain useful background but
do not create requirements beyond this document.

### 1.6 Phase numbering

This specification uses **Phase 4** to mean the next implementation phase. The repository's roadmap
historically labels "Phase 3" as memory/continuity and "Phase 4" as the proactive engine; the
implemented Phase 3 is the agent orchestration foundation. Renumbering the roadmap is a documentation
decision only and MUST NOT change this specification's scope or milestone order. The roadmap keeps
historical labels until the owner explicitly renumbers them.

---

## 2. Locked architecture decisions

### 2.1 Decision register

All decisions below are **LOCKED** for architecture and implementation planning. Locked means the
design is settled and MUST NOT be reopened without an explicit owner amendment. It does not authorize
implementation.

| ID | Locked decision | Milestone |
|---|---|---|
| D4-01 | Modular single-process extension; no microservices, broker or hosted vector database | M0 |
| D4-02 | SQLite memory store with optional embeddings and a deterministic lexical fallback | M1 |
| D4-03 | Durable experience index; `task_id` is identity; idempotent creation; non-unique objective hash | M1 |
| D4-04 | Metadata-first artifact registry; simulated Phase 4 verification; tombstone-safe deletion | M1 |
| D4-05 | Policy-decided automatic retention; no per-item approval for routine memory | M1 |
| D4-06 | Embedding-independent hybrid retrieval | M2 |
| D4-07 | Context budgets, ranking, manifests and provenance labels | M2 |
| D4-08 | Conservative resumption; never replay an uncertain side effect | M3 |
| D4-09 | Durable approvals plus narrow, expiring pre-authorized scopes | M4 |
| D4-10 | Contextual proactive foundation with inbox-only delivery | M5 |
| D4-11 | Capability descriptor v2 introduced incrementally | M1/M3/M4 |
| D4-12 | Deny-by-default scopes; memory, artifact and event content are untrusted data | M1/M4/M5 |
| D4-13 | Forward-only versioned migrations with verified online backup | M0 |
| D4-14 | M0–M6 seven-milestone sequencing | M0 |
| D4-15 | Artifact metadata durable; bytes remain at the source in Phase 4 | M1 |
| D4-16 | Experience metadata retained long-term until user deletion; shorter retention for obligations and working data | M1 |
| D4-17 | Deletion propagation and tombstone model across all domains | M1 |
| D4-18 | Epistemic classification with evidence-preserving promotion rules | M1 |
| D4-19 | Numerical retrieval acceptance thresholds on a fixed golden set | M2 |
| D4-20 | Migration acceptance on a verified copy of a real Phase 3 database | M0 |
| D4-21 | Artifact verification staged: simulated in Phase 4; real locator later | M1 |
| D4-22 | One deterministic `experience.created` event per task; distinct retry diagnostics | M1 |
| D4-23 | SQLite online backup API as the primary pre-migration backup; SHM not required; stopped-host fallback tested separately | M0 |
| D4-24 | Operation-ID tombstone idempotency; multiple historical tombstones permitted | M1 |

### 2.2 What is locked

The following are architecture, not preferences:

1. `task_id` is the identity of one experience. `objective_hash` is non-unique and never merges or
   suppresses a distinct experience.
2. `experience.created` is idempotent across retries, including retries with different attempt IDs.
3. Tombstone uniqueness uses a stable deletion `operation_id`; repeated legitimate deletion
   operations remain possible.
4. Artifact metadata deletion never implies physical file deletion.
5. Phase 4 artifact verification is simulated; real Windows filesystem work is deferred.
6. Memory distinguishes confirmed user facts, user intentions, user preferences, verified task
   outcomes, external claims, model-inferred candidates, and unknown/conflicting information.
7. Model-inferred information never silently becomes confirmed memory.
8. Retrieval works without embeddings; embeddings remain optional.
9. Long-term experience metadata remains until user deletion; temporary obligations and transient
   working data have shorter retention.
10. Deletion propagates across dependent records, indexes and caches; deleted content is not
    retrievable.
11. Deletion audit records are minimal, purpose-limited and retained only as long as necessary; no
    deleted content is retained indefinitely.
12. Migration and backup are verified before any existing database is changed.
13. SQLite online backup is the primary consistent-backup method; reopen and validate it. Independent
    copies of an active database and its WAL/SHM files are not a guaranteed backup.
14. Consequential actions require explicit approval; model output never grants authorization.
15. Real Windows control, physical file deletion, external monitoring, autostart, remote access and
    unrestricted desktop automation remain outside Phase 4.
16. The architecture stays modular without unnecessary infrastructure or dependencies.

### 2.3 Owner-confirmable parameters

These are **not architectural blockers** and do not reopen a locked decision. Safe defaults are in
force for implementation and testing; the owner may adjust them before production use.

| Parameter | Phase 4 default | When confirmation matters |
|---|---|---|
| Encryption | Rely on OS ACL and disk encryption; no new encryption dependency | Before storing real sensitive personal memory |
| Sensitive-category list | Health, financial account details, government identifiers, precise location history, private communications, biometric data; always explicit-user-action before durable storage | Before enabling automatic sensitive storage |
| Memory retention lengths | short 30 days, standard 365 days, long 5 years, permanent until deletion; ephemeral is not durable | Before enabling production memory |
| Follow-up retention | 1 year after completed/dismissed, then delete | Before production |
| Tombstone/audit retention | 365 days after the operation, then eligible for purge if no hold | Before production |
| Approval expiry | 15 minutes interactive; 24 hours for routine R1 grants | Before M4 production use |
| Proactive limits | 20 events per tick; 100 notifications/day; 1-hour cooldown per subscription/entity; 24-hour dedup window | Before M5 production use |
| Backup directory/retention | `%LOCALAPPDATA%\RIO\backups\`; no automatic deletion; keep until one successful post-migration start and owner acceptance | Before any live migration |
| Production model | No production model selected; deterministic-only operation MUST remain possible | Before enabling model-assisted extraction/relevance |

### 2.4 Change control

- A change to a locked decision requires an owner-approved amendment recorded in
  `docs/DECISIONS.md` and a new revision of this specification.
- A change to a milestone order requires the same.
- Clarifications that do not change behavior MAY be recorded as an erratum without reopening the
  architecture.
- No implementation agent may resolve a locked decision differently in code.

---

## 3. Baseline and constraints

### 3.1 Verified repository facts

The following facts are verified in the repository and constrain the design:

1. `PRAGMA user_version` is 1. `SqliteDatabase.InitializeAsync` creates schema v1 only when the
   database is empty, rejects newer versions, and has no migration runner.
2. The `Tasks.state` CHECK constraint is closed over `queued`, `running`, `cancel_requested`,
   `succeeded`, `failed`, `canceled`, `interrupted`, `needs_review`. Adding `awaiting_approval`
   requires a table rebuild in SQLite.
3. `CreateSubmissionAsync` creates a new session per submission and stores one user `Messages` row.
   There is no session-history endpoint.
4. Agent state is a JSON checkpoint (`AgentRunSnapshot`) stored in `Checkpoints.checkpoint_json` and
   mirrored into `TaskSteps`. There is no dedicated agent table.
5. `RecoverAfterUncleanShutdownAsync` marks nonterminal tasks `Interrupted` with
   `automaticResume:false`. The state machine allows `Interrupted -> NeedsReview` only.
6. `IApprovalGate` returns `Approved`, `Denied` or `NotProvided`; the default is `NotProvided`.
   Approval requests bind task, step, capability, argument hash and risk, but are not persisted.
7. IPC v1 has four operations: `health`, `submit-text`, `get-task`, `cancel-task`. Frame maximum is
   65,536 bytes; text maximum is 16,384 UTF-8 bytes; result maximum is 32,768 UTF-8 bytes; client
   deadline maximum is 10 seconds.
8. The capability descriptor contains ID, version, description, risk, side-effect flag, verification
   flag, and a small argument list. It has no scope, idempotency, restart-safety, platform,
   prerequisite, deprecation or reconciliation metadata.
9. No memory, experience, artifact, FTS or embedding tables exist. `docs/engineering/MEMORY_DESIGN.md`
   states that the memory schema is unapproved and vector search is deferred.
10. The model provider is shared by `ReasoningService` and `ModelAgentPlanner`; context and output
    budget changes affect both paths.
11. The database path is ACL-checked and broad write principals fail closed. Same-user processes are
    explicitly not isolated.
12. No proactive code exists. `Program.cs` registers initialization, single-instance, task worker and
    the named-pipe server only.
13. Task outcomes are thin: a completed task stores the plan snapshot, step rows, a `succeeded` state
    and a completion message; it does not store an objective summary, decisions, produced-artifact
    identity or follow-up obligations.
14. Artifacts are implicit only. The sandbox capability pack returns file names/content in memory;
    nothing indexes them durably.

### 3.2 Existing schema v1 tables

`Sessions`, `Tasks`, `Messages`, `TaskSteps`, `Checkpoints`, `StateTransitions`, `AuditEvents`.
`Messages`, `TaskSteps`, `Checkpoints` and `StateTransitions` reference `Tasks` with
`ON DELETE CASCADE`; `AuditEvents.task_id` uses `ON DELETE SET NULL`. The `Tasks` primary key is
`task_id`; `client_submission_id` is unique.

### 3.3 Existing execution, recovery and approval behavior

- The Phase 1 `TaskWorker` remains the default; `AgentTaskWorker` is opt-in with
  `Agent:Enabled=false`.
- Agent plans are limited to 8 steps, depth 5, 8,192 bytes, 2,048-byte arguments, 30 seconds per
  attempt and 60 seconds overall.
- Approval-required work currently ends as a failed task with `approval_required` because no durable
  approval channel exists.
- Startup recovery never resumes work automatically. Only `Interrupted -> NeedsReview` is allowed.
- Uncertain side effects are persisted as `OutcomeUnknown` and never retried.

### 3.4 Non-negotiable invariants

1. The model never authorizes or executes.
2. Every side effect has a persisted intent before invocation.
3. Uncertain side effects are never replayed.
4. All external input and model output are untrusted until validated.
5. Durable writes are not lost merely because a caller token is canceled.
6. The pipe is local-only and current-user; it is not a sandbox against same-user malware.
7. Deleted content MUST NOT remain retrievable through indexes, caches or derived summaries.
8. No locked decision changes without an owner amendment.

### 3.5 Dependency policy

- No new NuGet package is required by this specification.
- SQLite FTS5 is part of the bundled SQLite provider; verify support at startup.
- The SQLite online backup API is part of `Microsoft.Data.Sqlite`; verify it on Windows.
- `PeriodicTimer` is in the base library.
- Any encryption, document parser, embedding model or notification package is a separate approved
  dependency and MUST NOT be added by Phase 4 implementation without approval.

---

## 4. Architecture and component boundaries

### 4.1 Projects and responsibilities

| Project | Responsibility | May reference |
|---|---|---|
| `Rio.Contracts` | Protocol DTOs, IPC envelopes, `IModelProvider`, JSON options | Nothing domain-specific |
| `Rio.Core` | Task state machine, repository interfaces, reasoning responses, credential screening | `Rio.Contracts` |
| `Rio.Memory` | Memory categories, items, evidence, epistemic classes, scoring, links, dedup, conflicts, retention, retrieval ports | Contracts/Core domain types |
| `Rio.Experience` | Experience records, outcomes, decisions, obligations, entity/artifact links, search ports | Memory domain types |
| `Rio.Artifacts` | Artifact identity, locations, hash, verification state, extracted-text ports, summaries, tombstones | Memory domain types |
| `Rio.Context` | Context assembly, budgeting, ranking, manifests, summarization ports | Memory/Experience/Artifacts/Agent descriptors |
| `Rio.Approvals` | Approval requests, decisions, scope grants, expiry, policy binding | Contracts/Core |
| `Rio.Proactive` | Event envelope, subscriptions, correlation, relevance, quiet hours, notification policy, follow-ups | Memory/Experience/Artifacts/Approvals |
| `Rio.Agent` | (extend) descriptor v2, scope-aware policy port, restart/reconciliation metadata | Contracts/Core; not memory/experience/artifact/proactive |
| `Rio.Persistence` | SQLite stores, migration runner, backup service | All domain ports |
| `Rio.Runtime` | Composition root, workers, IPC v2 handlers, recovery coordinator | All projects |
| `Rio.Capabilities.Sandbox` | In-memory test capabilities and verifiers | Agent contracts |
| `Rio.Transport.NamedPipes` | Framed current-user pipe server/client | Contracts |

### 4.2 Dependency direction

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

Rio.Persistence implements ports from Core/Agent/Memory/Experience/Artifacts/Approvals/Proactive.
Rio.Runtime is the only composition root that wires concrete adapters.
```

Rules:

- `Rio.Memory`, `Rio.Experience`, `Rio.Artifacts`, `Rio.Context`, `Rio.Approvals` and `Rio.Proactive`
  MUST NOT reference SQLite, HTTP, named pipes or Ollama.
- `Rio.Agent` MUST NOT reference memory, experience, artifact or proactive modules. Integration
  happens in runtime composition and narrow ports.
- `Rio.Experience` and `Rio.Artifacts` MAY reference `Rio.Memory` domain types (entities, scopes) but
  not its store implementation.
- `Rio.Persistence` MAY implement multiple store interfaces but MUST NOT contain policy.
- `Rio.Contracts` remains transport-agnostic.
- Project-boundary tests MUST fail if a forbidden reference is introduced.

### 4.3 Runtime composition and feature flags

All new behavior is disabled by default until its milestone is accepted:

```text
Memory:Enabled=false
Experience:Enabled=false
Artifacts:Enabled=false
Approvals:Enabled=false
Proactive:Enabled=false
Embeddings:Enabled=false
Migration:AutoApply=false
```

When a feature is disabled, the runtime keeps the Phase 3 behavior. Disabled features MUST NOT write
domain rows. Tests enable the feature explicitly against temporary databases.

### 4.4 Data flow

```text
client -> IPC -> RuntimeRequestHandler -> ITaskRepository (durable task)
       -> worker (TaskWorker or AgentTaskWorker)
       -> context assembler (bounded, manifested)
       -> planner (IModelProvider) -> validated AgentPlan
       -> orchestrator -> policy/approval -> adapter -> verifier
       -> experience/artifact/memory projection
       -> durable snapshot/report -> get-task / experience-get / artifact-get
```

Invariants:

- Durable intent precedes any side effect.
- Experience and artifact projection happen in the same terminal transition or in a recoverable,
  idempotent follow-up transaction.
- Retrieval filters scope and sensitivity before ranking.
- Context assembly never exceeds the provider or byte budget.

### 4.5 Single-process decision (D4-01)

A separate memory/artifact service, event broker or hosted vector database adds lifecycle, IPC,
authentication, backup and failure modes without a demonstrated need for a single-user local runtime.
Phase 4 stays in one process. A future capability that needs isolation uses the approved out-of-process
worker boundary in D-017, not an ad hoc service.

### 4.6 Logging and observability

- Logs contain IDs, hashes, counts, versions, durations and reason codes by default.
- Logs MUST NOT contain memory content, experience objectives, artifact names/paths, extracted text,
  raw prompts, model output, approval arguments or secrets.
- Structured event names mirror audit event types.
- Every milestone exposes enough diagnostics for manual acceptance: retrieval mode, degraded state,
  budget usage, migration version, backup result, recovery decision and notification suppression
  reason.

---

## 5. Data ownership, lifecycle and retention

### 5.1 Aggregates and owners

| Aggregate | Owner | Identity | Primary lifecycle |
|---|---|---|---|
| Task | `Rio.Core` / `Rio.Persistence` | `task_id` | Existing Phase 3 behavior; v2 adds `awaiting_approval` |
| Memory item | `Rio.Memory` | `memory_id` | Candidate/active/superseded/contradicted/deleted/expired |
| Experience | `Rio.Experience` | `experience_id`; unique `task_id` | Created at terminal state; long-term |
| Artifact | `Rio.Artifacts` | `artifact_id` | Active/missing/moved/modified/deleted/redacted |
| Artifact text | `Rio.Artifacts` | `(artifact_id, extractor_id)` | Derived; independently deletable |
| Approval | `Rio.Approvals` | `approval_id` | Pending/approved/denied/expired/revoked/consumed |
| Scope grant | `Rio.Approvals` | `grant_id` | Active/revoked/expired/exhausted |
| Event subscription | `Rio.Proactive` | `subscription_id` | Active/paused/disabled/expired |
| Follow-up | `Rio.Experience` / `Rio.Proactive` | `follow_up_id` | Open/suggested/accepted/dismissed/completed/expired |
| Context manifest | `Rio.Context` | `manifest_id` | Append-only audit; IDs/hashes only |

### 5.2 Cross-aggregate references

1. `TaskExperiences.task_id` is a **logical historical reference**, not a foreign key. An experience
   survives task-row deletion and is never cascaded away with the working task.
2. `ExperienceArtifacts.artifact_id` uses `ON DELETE RESTRICT`. A hard artifact purge MUST detach
   links first or be blocked.
3. `ArtifactTombstones` has no foreign key to `Artifacts`; tombstones survive hard purge.
4. `FollowUps.experience_id` uses `ON DELETE CASCADE`; experience-owned obligations are removed with
   the experience. Proactive follow-ups have `experience_id = NULL` and survive.
5. Polymorphic references (`Embeddings.owner_id`, `EventContextLinks.target_id`) have no SQL foreign
   key. Their owning store MUST delete or invalidate them in the same transaction as the source
   deletion, and tests MUST prove no orphan remains.
6. `MemoryLinks`, `MemoryConflicts`, `MemoryEvidence` and `MemoryItemEntities` use `ON DELETE CASCADE`
   at the memory endpoints.
7. `MemoryScopes` uses `ON DELETE RESTRICT`; a scope with live rows cannot be deleted.
8. `AuditEvents.task_id` keeps `ON DELETE SET NULL`; audit identity is `event_key`, not `task_id`.

### 5.3 Transaction boundaries

- Memory item + evidence + links + FTS/embedding rows: one transaction.
- Experience + decisions + follow-ups + links + `experience.created` audit: one transaction, or an
  idempotent replay if the audit write fails after commit.
- Artifact status/redaction + derived rows + link detachment + tombstone + deletion audit: one
  transaction; the post-commit completion audit is retryable and idempotent.
- Approval decision + task transition + audit: one transaction.
- Event occurrence + context links + notification/follow-up + audit: one transaction per event.
- Index rebuilds, cache eviction and context-cache cleanup run after commit and MUST be idempotent.

### 5.4 Retention classes

| Data | Retention | Deletion behavior |
|---|---|---|
| Experience record, outcome and decision summaries | **Long-term until user deletion; no universal expiry** | Tombstone/audit with ID/hash; remove search text |
| Experience follow-ups | Until completed/dismissed + 1 year (OWNER-CONFIRMABLE) | Archive, then delete |
| Transient working data | Task end | Discard; never durable |
| Artifact metadata and location history | Until artifact is deleted, independent of experience deletion | Tombstone with hash only |
| Artifact extracted text | Until text deletion or artifact deletion | Delete row, FTS and embeddings |
| Memory item | Per retention class; active items may be long-lived | Soft delete then hard purge on user request |
| Raw task step rows and checkpoints | Existing task retention (unchanged) | Unchanged |
| Full conversation messages | Existing retention (unchanged) | Unchanged |
| Deletion tombstones | 365 days, then eligible for purge if no hold (OWNER-CONFIRMABLE) | No content; minimal metadata |
| Security/approval/migration audit | 365 days (OWNER-CONFIRMABLE) | Minimal metadata only |
| Context manifests | 365 days | IDs/hashes/sizes only; mark deleted refs |

Memory defaults (OWNER-CONFIRMABLE): `short` 30 days, `standard` 365 days, `long` 5 years,
`permanent` until user deletion. `ephemeral` working memory is not stored in `MemoryItems`.

### 5.5 Long-term experience retention (D4-16)

Useful experience metadata is retained by default until the user deletes it. There is no universal
five-year expiry. Retention is governed by explicit policy, privacy controls and retention classes,
not one fixed period. The history that answers "what did we do, why, what was produced and what is
still outstanding" MUST survive far longer than conversational detail.

### 5.6 Temporary obligations and transient data

- Follow-up obligations are shorter-lived than the experience that produced them. Default: one year
  after completion/dismissal.
- Working memory is task-scoped and discarded at task end.
- Cached retrieval results and assembled context content are not durable. Only manifests may remain.
- Raw conversation and task-step records keep their existing retention and are not promoted wholesale
  into memory or experience.

### 5.7 Audit and tombstone minimalism

Deletion audit records MUST contain only what is necessary to prove that a deletion happened and to
prevent accidental reuse: entity kind, opaque ID, content hash, scope ID, deletion kind, reason code,
actor, timestamp and tombstone ID. They MUST NOT contain deleted content, filenames, paths, objectives,
summaries, extracted text, evidence payloads or secrets. Audit and tombstones MUST NOT be retained
indefinitely without a documented purpose.

### 5.8 Export

- Memory, experience and artifact metadata export is user-initiated, bounded and audited.
- Export is written to an owner-approved path; it is not streamed unbounded over IPC.
- Export includes provenance and timestamps but excludes secrets and internal-only audit fields.
- Export files are not automatically deleted by RIO.
- Every export writes a minimal audit event with counts and the destination category, not content.

---

## 6. Memory classification and evidence

### 6.1 Categories

| Category | Purpose | Default durability | Examples |
|---|---|---|---|
| Working | Context for the active task | Task-scoped, ephemeral | current plan, retrieved snippets, budget state |
| Episodic | What happened, bounded | Configurable retention | task completed, event occurred, conversation summary |
| Semantic | Facts and preferences | Durable after policy | "prefers concise answers", "lives in ..." |
| Project | Project context, decisions, files | Durable, scoped | "BourseX uses .NET 10" |
| Procedural | Learned reusable workflow | Durable, versioned | "how to produce the 2D style" |

Working memory is **not** a durable `MemoryItems` row. It is a bounded context snapshot attached to
the task/checkpoint and discarded at terminal completion.

### 6.2 Record model

```text
MemoryItem
  memoryId            stable id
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
  sourceState         active | source_deleted
  validFromUtc        optional
  validToUtc          optional (null = open)
  createdUtc / updatedUtc
  lastAccessedUtc / accessCount
  retentionClass      ephemeral | short | standard | long | permanent
  expiresUtc          optional
  sourceKind          user_explicit | task_outcome | conversation | project_file | event | artifact
  sourceRef           task/session/message/file/artifact/event id
  sourceTrust         trusted_user | system | untrusted_external | model_inferred
  sourceHash          hash of the source fragment
  extractionMethod    deterministic | model_assisted | user_created
  modelRef            optional; recorded only if a model influenced extraction
  policyVersion       policy that allowed storage
  contentHash         dedup hash
  supersedesMemoryId  optional
  derivedStale        boolean
```

`MemoryEvidence` stores one row per independent source reference. Evidence is preserved even when a
derived summary is regenerated or a higher-class item supersedes an older item.

### 6.3 Epistemic classes (D4-18)

Every durable memory item carries an explicit class. The class is application-assigned and is not a
model opinion.

| Class | Meaning | May be asserted as fact? | Typical source |
|---|---|---|---|
| `confirmed_user_fact` | User explicitly stated a present/stable fact | Yes | Explicit user statement |
| `user_intention` | Plan, possibility, hope or future intent | **No** | "I might learn Rust next year" |
| `user_preference` | Stated or repeatedly evidenced preference | Yes, as a preference | "I prefer concise answers" |
| `verified_task_outcome` | Outcome verified by application/capability | Yes, scoped to the task | Verified step/result |
| `external_claim` | Claim from a document, web page or event | **No** (attributed claim only) | External content |
| `model_inferred_candidate` | Model-generated candidate | **No** until promoted | Extraction model |
| `unknown_conflicting` | Evidence conflicts or is insufficient | **No**; surface uncertainty | Conflict detection |

### 6.4 Evidence rules

1. **Intention is not fact.** "I might learn Rust next year" is stored as `user_intention` with a
   future/conditional validity window and its original language preserved. It MUST NOT become "User
   is learning Rust" or "User knows Rust". Only an explicit present-tense statement can create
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
   `unknown_conflicting`; retrieval MUST show uncertainty rather than choose silently.

### 6.5 Confidence ceilings

| Class | Max confidence without promotion | Promotion path |
|---|---|---|
| `confirmed_user_fact` | 100 | Already confirmed; edits create a new version |
| `user_preference` | 100 (as preference) | Explicit statement or repeated behavior + confirmation |
| `user_intention` | 90 | Only a new explicit statement can convert to fact |
| `verified_task_outcome` | 100 (task-scoped) | Application verification record |
| `external_claim` | 60 | Trusted source + independent corroboration + user confirmation |
| `model_inferred_candidate` | 50 | User confirmation or verified independent evidence |
| `unknown_conflicting` | 40 | Resolve conflict with evidence; never auto-assert |

These ceilings are normative. A class ceiling MAY be lowered by configuration but MUST NOT be raised
without an owner amendment.

### 6.6 Promotion rules

Promotion is an application-owned operation, never a model call:

```text
IMemoryStore.PromoteAsync(memoryId, newClass, independentEvidenceRef)
```

The store MUST:

1. Reject a promotion whose evidence reference is the item itself or another model-inferred item.
2. Require a user confirmation, verified task outcome, or trusted application source.
3. Preserve the original item and evidence; create a new active version or update the class with an
   audit record, according to the correction rules in §6.7.
4. Audit `memory.promoted` with old class, new class, evidence ID and timestamp; no content.

Repeated model output alone is never sufficient evidence.

### 6.7 Update, supersession, conflict and correction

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
- **Correction:** a user edit creates a corrected `confirmed_user_fact` or `user_preference` version
  with `source_kind=user_explicit`, `extraction_method=user_created`, and an audit event. Corrections
  override inference and lower-class items.
- **Intention expiry:** intentions become `expired` or stale after their validity window; they are
  never converted into facts by the passage of time.
- **Deletion:** removes content and indexes; dependent summaries are marked stale (§9).

### 6.8 Automatic-retention matrix (D4-05)

| Category | Default action | Approval | Notes |
|---|---|---|---|
| Stable preference (explicit user) | **Auto-store active** | None | "prefers concise answers"; high confidence |
| Stable preference (inferred) | Store as candidate, promote on repetition | None | Needs repeated evidence or user confirmation |
| User goals / evolving facts | **Auto-store with validity** | None | New value supersedes old; intentions stored as `user_intention`, not fact |
| User intentions / possibilities | **Auto-store as intention** | None | Future/conditional; never asserted as present fact |
| Project decisions | **Auto-store** | None | Link to project scope and experience |
| Important events | **Auto-store episodic** | None | Bounded summary; retention class applies |
| Task outcomes | **Auto-store experience** | None | Structured record, not a transcript |
| Artifact records | **Auto-store metadata** | None | Availability simulated separately in Phase 4 |
| Temporary information | **Working memory only** | None | Not durable by default; expires at task end |
| Sensitive personal data | **Restricted store** | Policy-gated; explicit user action | Higher protection, narrower retrieval |
| Credentials/secrets | **Never stored** | N/A | Screen and drop; audit a redacted event only |
| External untrusted content | Candidate only, low trust | None to store candidate | Never auto-promoted to trusted fact |
| Model-inferred facts | Candidate only, `model_inferred_candidate` | None unless sensitive | Repetition never self-promotes |

### 6.9 Sensitive categories and credentials

The proposed always-explicit categories are health, financial account details, government
identifiers, precise location history, private communications content and biometric data. This list is
OWNER-CONFIRMABLE before production. Until confirmed, the implementation MUST treat these categories
as sensitive and MUST NOT auto-store them.

Credentials and secrets:

- Reuse the existing credential-like input screening.
- Detect common secret shapes (keys, tokens, passwords, connection strings, private-key blocks) and
  refuse durable storage; do not echo the value in logs or audit.
- If a user explicitly asks to remember a secret, refuse and explain that RIO does not store
  credentials; offer a future dedicated credential store as a separate approved feature.
- Memory is never a credential store, and retrieval MUST NOT surface a secret-shaped string.

### 6.10 Scoring and explainability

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

Store score reasons as bounded JSON so the user can see why an item exists. The model's suggestion is
clamped and recorded separately; it never sets the final score or class.

### 6.11 Extraction and consolidation lifecycle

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
promoted wholesale. Consolidation is batch, with `derived_from` links, deterministic template fallback
when no model is available, idempotent per cluster version, and summaries never replace source records
unless retention allows.

### 6.12 Search and embeddings

- Memory keyword search uses FTS5 when available; otherwise the deterministic token fallback in
  Appendix A.
- Embeddings are optional derived data stored in `Embeddings(owner_kind='memory', owner_id)`.
- Deleting a memory item deletes its evidence, links, entity joins, FTS rows and embeddings.
- Semantic search is a ranking enhancement only; every required scenario passes without it.

### 6.13 Memory tests

- CRUD, provenance, dedup, supersession, conflict, correction and retention.
- Epistemic class assignment for every class and ceiling.
- Intention-vs-fact regression: "might learn Rust" never becomes "is learning Rust".
- Repeated model guesses never self-promote; promotion requires independent evidence.
- External claims remain attributed; verified outcomes require application verification.
- Unknown/conflicting items surface both values.
- Evidence preservation across updates and corrections.
- Credential rejection and secret screening.
- Sensitive categories are not auto-stored before confirmation.
- Scope isolation and sensitivity filtering before ranking.
- Export excludes secrets and audits counts.
- Deletion removes content, evidence, links, FTS and embeddings.

---

## 7. Experience identity and audit idempotency

### 7.1 Record model

```text
TaskExperience
  experienceId          stable id
  taskId                unique logical identity
  sessionId             optional historical reference
  scopeId               project/user scope
  objective             original user objective, bounded and sanitized
  objectiveHash         dedup/normalization hash, non-unique
  createdUtc / startedUtc / completedUtc
  outcome               succeeded | failed | canceled | interrupted | partial
  executionSummary      bounded, human-readable what-happened summary
  outcomeSummary        bounded result statement
  decisionSummary       bounded list of choices made and why
  importance            0..100
  sensitivity           normal | personal | sensitive
  retentionClass        long_term
  status                active | archived | redacted | deleted
  sourceTrust           trusted_user | system | model_inferred
  policyVersion
  lastVerifiedUtc
  contentHash
  derivedStale
```

Related records: `ExperienceEntities`, `ExperienceArtifacts`, `ExperienceDecisions`, and `FollowUps`
(experience-owned rows).

`ExperienceDecisions` captures product/task decisions that matter later (for example, "chose SQLite
over a document store"), not low-level step logs. Step-level detail remains in `TaskSteps` and the
checkpoint.

### 7.2 Identity: `task_id` (D4-03)

The unique identity of one experience is **`task_id`**, not the objective.

- `task_id` is unique and is the only uniqueness constraint that represents identity.
- Multiple independent tasks MAY have identical objectives and identical `objective_hash` values.
  Each keeps its own `experience_id`, timestamps, outcome, artifacts and follow-ups, and each MUST
  remain independently retrievable.
- `objective_hash` is a **non-unique retrieval and deduplication-suggestion key only**. It may find
  "similar earlier tasks", but it MUST NEVER merge, overwrite or suppress a distinct experience.
- A deduplication suggestion is advisory UI/retrieval metadata; it is never stored as a merge and
  never deletes history.

### 7.3 Idempotent creation

Creation MUST be idempotent for the same `task_id`, including retries, duplicate worker delivery and
crash recovery. A second attempt returns the existing record rather than inserting a new one.

Normative algorithm:

```text
BEGIN IMMEDIATE
  existing = SELECT experience_id, objective_hash FROM TaskExperiences WHERE task_id = @taskId
  if existing is not null:
      if existing.objective_hash != @objectiveHash:
          INSERT OR IGNORE AuditEvents(
            event_key='experience.identity_mismatch:' || @taskId || ':' || @objectiveHash,
            event_type='experience.identity_mismatch', ...)
      INSERT OR IGNORE AuditEvents(
        event_key='experience.creation_retry:' || @attemptId,
        event_type='experience.creation_retry', ...)      -- diagnostic only
      COMMIT
      return existing
  INSERT INTO TaskExperiences(...)
  INSERT OR IGNORE AuditEvents(
    event_key='experience.created:' || @taskId,
    event_type='experience.created', ...)                 -- exactly one per task
  INSERT OR IGNORE AuditEvents(
    event_key='experience.creation_attempt:' || @attemptId,
    event_type='experience.creation_attempt', ...)        -- diagnostic only
COMMIT
return inserted
```

If the task's objective was edited or normalized differently, the existing row is not overwritten
silently. Record `experience.identity_mismatch` and keep the original objective unless an explicit
user correction is applied.

### 7.4 Audit event identity (D4-22)

Attempt IDs are not a safe deduplication key because a retry may carry a new attempt ID. The logical
`experience.created` event is **exactly one per task**:

- Its `event_key` MUST be deterministic, for example `experience.created:<task_id>`.
- `AuditEvents.event_key` has a unique partial index (`WHERE event_key IS NOT NULL`), so repeated
  inserts are ignored.
- Repeating creation with a different attempt ID MUST NOT create a second `experience.created` event.
- The event details include `experience_id`, `task_id`, `outcome`, `objective_hash` and timestamp; no
  objective text.

Retry diagnostics are separate event types:

- `experience.creation_attempt` with `event_key=experience.creation_attempt:<attemptId>`.
- `experience.creation_retry` with `event_key=experience.creation_retry:<attemptId>`.
- They may legitimately be multiple and are never counted as creation events.

Identity mismatch auditing is preserved:

- `experience.identity_mismatch` is its own event type.
- It may occur more than once with different observed hashes.
- It is never suppressed by the creation-event uniqueness rule.
- Details contain expected/observed hashes and timestamps only.

### 7.5 Outcomes, decisions and follow-ups

- **Every terminal task** that reaches a terminal state while experience recording is enabled produces
  exactly one experience. Tasks already terminal before enablement are not automatically backfilled in
  Phase 4; this is a documented limitation, not a silent omission.
- **Failed/canceled tasks:** record the failure class and summary; do not store sensitive error
  payloads verbatim.
- **Partial tasks:** record outcome `partial` with the last verified step and open follow-ups.
- **Repeated objectives:** independent experiences; the objective hash supports candidate retrieval
  and a deduplication suggestion, never a storage merge.
- **User correction:** corrections create a new experience version or update the summary with an audit
  event; the original objective is not silently rewritten.
- **Experience deletion:** removes experience-owned decisions, follow-ups, entity links and artifact
  links. Independently retained artifacts and their metadata remain. Memory derived from the
  experience gets `source_state='source_deleted'` and is surfaced for review.

### 7.6 What is indexed and what is not

Indexed: objective, bounded execution/outcome/decision summaries, outcome class, timestamps,
task/session references, scope, entities, produced/referenced artifacts and follow-ups.

Not indexed by default: full prompts, full model output, raw tool payloads, secrets, or complete
conversation transcripts. Raw step records remain in the existing task tables under their own
retention; experience records reference them.

### 7.7 Experience tests

- Creation for every terminal outcome.
- Exactly one row per task and same ID returned across retries with different attempt IDs.
- Exactly one `experience.created` event; retry diagnostics may be multiple; mismatch events preserved.
- Identical objectives remain distinct and independently retrievable.
- Objective-hash candidate recall is non-unique and never merges.
- Entity/artifact links, decisions and follow-ups.
- Experience deletion does not delete artifacts or memory; derived memory is flagged.
- Retention, redaction and correction.
- No transcript duplication.

---

## 8. Artifact lifecycle, deletion and tombstones

### 8.1 Purpose

The registry MUST answer: what was it, who asked for it, when, where was it, does it still exist, has
it changed, and what is it about. A stored path is a hint, never proof of existence.

### 8.2 Kinds and provenance

| Kind | Example | Bytes owned by RIO? |
|---|---|---|
| `created` | PDF/report generated by a capability | No in Phase 4; written by a future adapter |
| `downloaded` | file fetched from an approved source | No |
| `modified` | existing file changed by a capability | No |
| `referenced` | file the user pointed RIO to | No |

Phase 4 registers metadata only. It does not implement a real filesystem capability, copy bytes or
read arbitrary paths.

### 8.3 Record model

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
  derivedStale
  extractedTextState   none | pending | available | failed | not_permitted
  sourceTrust
```

### 8.4 Metadata, text, summary and bytes

The registry keeps four concepts distinct:

1. **Metadata** — identity, names, dates, size, hash, provenance, associations. Durable and small.
2. **Extracted text** — derived, optional, permission-dependent, may be large; stored separately and
   deletable without losing identity.
3. **Summary** — model- or policy-generated description; regenerable, marked derived.
4. **Bytes** — owned by the source location, not by RIO in Phase 4.

Rules:

- A path is a **hint**, never proof of existence. `existence_state` is authoritative for availability.
- `content_hash` identifies bytes; if the file changes, the hash no longer matches and status becomes
  `modified_externally` until reverified.
- Artifact IDs are stable across moves and renames.
- Soft deletion is the default: identity, hash and tombstone survive; content-bearing fields are
  redacted.
- Extracted text and summaries can be deleted independently without touching identity or the file.

### 8.5 State machine

| Condition | Detection | Action |
|---|---|---|
| File moved/renamed | Primary path missing; same hash found under an approved root (future adapter) | Add `ArtifactLocations` entry, mark `moved`, keep ID |
| File deleted externally | Path missing on simulated probe | `existence_state=missing`, `status=missing`; metadata retained |
| File modified externally | Hash differs at verification | `status=modified_externally`, record new hash/time, keep old hash history |
| File replaced by different type | MIME/size/hash differ | Same as modified; require user confirmation before treating as the same artifact |
| Unreachable location | Timeout/denied | `unverified`, do not guess |
| Content appears elsewhere | Hash match | Candidate relocation only; require policy/user confirmation before repair |

Verification is on demand and bounded: on retrieval, on explicit user request, or on a low-frequency
scheduled check with a strict per-run cap. No background full-disk scanning.

### 8.6 Simulated verification (D4-21)

**Phase 4 MUST use simulated verification only.**

- `SimulatedArtifactLocator` implements `IArtifactLocator` against in-memory fixtures and test doubles.
  It exercises metadata, probe responses and every availability transition without touching the real
  filesystem.
- Tests MUST prove: `present -> missing`, `missing -> present` (restored), `present -> moved`,
  `present -> modified_externally`, `unverified -> present/missing`, timeout/denied handling, and the
  corresponding `existence_state`/`status`/`last_verified_utc` changes.
- Phase 4 MUST NOT claim actual Windows file-existence verification. Reports and docs say
  "simulated" wherever a probe result is shown.
- Verification results record `verification_stage='simulated'` so historical data is never mistaken
  for real evidence.
- Phase 4 MUST reject an attempt to write `verification_stage='real'`.

**Future real locator (DEFERRED).** A reviewed adapter must require explicitly approved roots (no
broad home-directory or drive-wide grants), safe path canonicalization, traversal and reparse-point
protection, device/UNC rejection unless approved, bounded time/size/concurrency limits, and no
elevation. Real verification is opt-in, disabled by default and separate from metadata registration.
A real probe may stat and hash within the approved scope only; it never returns file bytes to the
domain and never scans outside approved roots. Real adapters require separate owner approval and a
separate capability review.

### 8.7 Deletion events

Revision 2 conflated several events under `deleted`. Phase 4 separates them:

| Event | What changes | What survives | Physical file |
|---|---|---|---|
| **File deleted externally** | `existence_state=missing`; `status=missing`; location marked missing; `last_verified_utc` set | Artifact identity, filename, hash, task/experience links, history | Already gone; RIO does nothing |
| **Artifact metadata redacted by user** | `status=redacted`; display name, filename, URI, summary and locations redacted; sensitive fields cleared; tombstone written | Artifact ID, scope, hash, deletion audit | Untouched |
| **Artifact permanently deleted from RIO** | Soft delete, then hard purge after retention/confirmation; row removed; links detached | `ArtifactTombstones` row (ID, hash, scope, reason, timestamps) and audit | **Untouched** |
| **Extracted text deleted independently** | `ArtifactText` rows removed; `extracted_text_state=none` | Artifact record, summary, locations, links | Untouched |
| **Historical experience deleted** | Experience and its decisions/follow-ups/link rows removed | Independently retained artifacts and their metadata | Untouched |
| **Physical file deletion by a future capability** | Separate approved capability action; records a deletion tombstone and audit | Artifact metadata/tombstone unless separately deleted | Deleted by the capability |

Hard rules:

1. **External file deletion never erases historical artifact metadata.** `missing` is a state, not a
   deletion.
2. **Artifact deletion never deletes a physical file.** Physical deletion is a separate capability
   action, never part of metadata cleanup, and is **DEFERRED** beyond Phase 4.
3. **Experience deletion never cascades to artifacts.** `ExperienceArtifacts` cascades only when the
   experience is deleted; `Artifacts` is a separate aggregate. An artifact referenced by several
   experiences remains after any one experience is removed.
4. **Tombstones survive purges.** `ArtifactTombstones` has no foreign key to `Artifacts`, so purging
   an artifact cannot remove it. Tombstones contain no filename, path, summary or extracted text.
5. **No dangling foreign keys.** `ExperienceArtifacts.artifact_id` uses `ON DELETE RESTRICT` (hard
   purge is blocked while a link exists) or is detached explicitly before purge; every purge path is
   tested with `PRAGMA foreign_key_check`.
6. **Derived data is invalidated or deleted:** extracted text, summaries, FTS rows, embeddings,
   context-manifest references and cached retrieval results. Stale summaries are marked
   `derived_stale` and regenerated only from still-retained sources.

### 8.8 Tombstone model (D4-24)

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
CREATE UNIQUE INDEX UX_ArtifactTombstones_Operation ON ArtifactTombstones(operation_id);
CREATE INDEX IX_ArtifactTombstones_Artifact ON ArtifactTombstones(artifact_id, deleted_utc);
```

Tombstone rules:

- `operation_id` is a stable, caller- or system-assigned idempotency key for **one** deletion
  operation. A retried request reuses it; a repeated operation returns the existing tombstone.
- Multiple tombstones MAY exist for the same `(artifact_id, deletion_kind)` when they represent
  separate legitimate operations over time. Historical tombstones are not overwritten.
- Repeated extracted-text deletion after re-extraction creates a new tombstone (new operation ID), not
  an update of the old one.
- Tombstones have no FK to `Artifacts`, so hard purge cannot remove them.
- A tombstone is never deleted while its audit/legal retention applies.
- Phase 4 MUST write `physical_file_action='none'`. `requested` and `completed` are reserved for a
  future approved physical-delete capability.
- The Phase 4 store boundary MUST also reject `deletion_kind='physical_delete'`; the enum value exists
  in the schema only so a future approved capability does not require a schema migration. Accepting it
  in Phase 4 would contradict the locked "no physical deletion" decision.

### 8.9 Deletion transaction and audit ordering

Every deletion path:

1. Authorize the request and resolve scope; reject cross-scope or unauthorized deletion.
2. Begin one SQLite transaction.
3. Write the append-only audit event `artifact.deletion_started` with IDs/hashes and reason; never
   content.
4. Update `Artifacts` status and redact/clear content-bearing fields (or delete on hard purge).
5. Delete or invalidate derived rows: `ArtifactText`, FTS entries, embeddings, summary stubs and
   context/cache references.
6. Detach or restrict-cascade links (`ExperienceArtifacts`, `ArtifactEntities`, `ArtifactLocations`)
   according to the event; insert the tombstone with its stable `operation_id` (idempotent on retry).
7. Run `PRAGMA foreign_key_check` for affected tables.
8. Commit.
9. Write `artifact.deletion_completed` with the tombstone ID (post-commit; if it fails, the tombstone
   is the durable record and the event is retried idempotently).

Rules: tombstone creation and status change are atomic with the transaction. Asynchronous cleanup
(search index rebuild, context-cache eviction) runs only after commit and is idempotent; it MUST NOT
delete a tombstone. A crash before commit leaves the artifact unchanged; a crash after commit leaves a
tombstone and a retryable audit event.

### 8.10 Artifact retrieval behavior

- Search by name, extension, summary, extracted text, project, entity, task, date range and hash.
- A vague reference ("the PDF about the budget") is resolved by combining recent/related experience,
  entity/project match, artifact summary/text match, and temporal proximity.
- If multiple candidates match, return a ranked shortlist with task, date, size and location, and
  state uncertainty explicitly.
- Always report `existence_state`; never say "here is the file" when it is missing or unverified.
- Phase 4 reports simulated availability; it never reports real filesystem verification.

### 8.11 Artifact tests

- Create/reference/modify/move/delete/missing transitions.
- Hash mismatch, duplicate names, vague-reference ranking and existence reporting.
- Independent text deletion, metadata redaction and permanent metadata deletion.
- Extract -> delete -> re-create -> delete produces multiple historical tombstones.
- Retry with the same operation ID produces one tombstone; different operation IDs produce history.
- Experience deletion does not cascade to artifacts; no dangling links.
- Tombstone survival after hard purge.
- `PRAGMA foreign_key_check` is clean after every path.
- Derived index invalidation and audit ordering.
- Phase 4 rejects real verification and physical file action.
- No real filesystem access in any test.

---

## 9. Deletion propagation, retention and audit

### 9.1 Propagation matrix (D4-17)

Deletion is a cross-cutting operation; deleting one record MUST NOT leave dangling references, stale
search results or resurrected content in caches.

| Delete trigger | Propagates to | Must **not** delete | Audit/tombstone retained |
|---|---|---|---|
| Memory item deleted | `MemoryEvidence`, `MemoryItemEntities`, endpoint `MemoryLinks`, `MemoryConflicts`, FTS row, embeddings, derived memory marked stale | Experience, artifact, task, raw message | Memory ID, content hash, scope, reason, timestamp |
| Experience deleted | `ExperienceDecisions`, experience-owned `FollowUps`, `ExperienceEntities`, `ExperienceArtifacts` link rows | Artifacts and their metadata; memory items (flagged `source_deleted`) | Experience ID, task ID, outcome, deletion reason |
| Artifact metadata deleted | `ArtifactText`, `ArtifactLocations`, `ArtifactEntities`, `ExperienceArtifacts` links, FTS row, embeddings | Physical file; other artifacts; experiences | Artifact ID, hash, scope, tombstone ID |
| Extracted text deleted | `ArtifactText` row, its FTS rows and text embeddings | Artifact record, identity, locations, summary | Artifact ID, extractor ID, text hash |
| Summary deleted | Summary field cleared; `derived_stale` marker | Source memory/experience/artifact rows | Summary hash, derivation timestamp |
| Entity orphaned | `MemoryItemEntities`/`ArtifactEntities`/`ExperienceEntities` joins | Entity row if still referenced elsewhere | Entity ID, canonical name hash |
| Context cache invalidated | Cached sections/results containing deleted IDs | `ContextManifests` audit row (IDs/hashes only) | Manifest ID, deleted-ref marker |
| FTS row deleted | Virtual table row or `SearchTerms` row; content-table row | Source content if independently retained | Row key/hash |
| Event target deleted | `EventContextLinks` rows for that target | Event occurrence and notification audit | Event ID, target kind/ID, reason |

### 9.2 Mandatory rules

1. **No dangling foreign keys.** Cross-aggregate references use explicit `ON DELETE SET NULL` or
   `ON DELETE RESTRICT`; hard purge is blocked while a restrict reference exists and must detach it
   first. Every deletion path runs `PRAGMA foreign_key_check`.
2. **Derived data is removed or invalidated in the same transaction** where feasible: FTS rows,
   embeddings, extracted text, summaries, entity joins and link rows. Asynchronous index rebuilds run
   after commit and are idempotent.
3. **Context manifests may remain as audit**, because they contain IDs, hashes, sizes and budget only.
   They are marked `contains_deleted_refs=1`; cached content is deleted immediately.
4. **Summaries are never silently kept as if current.** A summary that depended on deleted content is
   either deleted or marked `derived_stale` and excluded from retrieval until regenerated.
5. **Experience deletion does not delete memory or artifacts.** Memory derived from the experience
   keeps its own record but gets `source_state='source_deleted'`; it is surfaced for user review and
   is not silently promoted or re-asserted.
6. **Artifact deletion never touches the physical file** (§8.7). A future physical-delete capability
   is a separate approved action and writes its own tombstone.
7. **Deletion is idempotent per operation.** Repeating a request with the same stable operation ID
   returns the existing tombstone and does not duplicate it. Separate legitimate operations of the
   same kind create separate historical tombstones.
8. **Deletion audit is minimal.** See §5.7 and §9.3.

### 9.3 Allowed and forbidden audit metadata

Allowed after deletion: entity kind and opaque ID, content hash, scope ID, deletion kind, reason code,
actor, timestamps, tombstone ID, and counts.

Forbidden: content text, objective text, filenames, paths, summaries, extracted text, evidence
payloads, secrets, raw arguments, prompts or model output.

### 9.4 Audit retention

- Deletion tombstones: 365 days by default, then eligible for purge if no legal/audit hold.
- Security/approval/migration audit: 365 days by default.
- No deleted content is retained indefinitely.
- The owner may lengthen retention only through an explicit policy amendment; the default MUST NOT
  become "forever".

### 9.5 Context cache and manifests

- Phase 4 does not persist assembled context content. Only `ContextManifests` (IDs, hashes, sizes,
  budget) are durable.
- In-memory retrieval/context caches are evicted on any relevant deletion before the deletion
  transaction commits (or immediately after commit, with a generation counter that prevents stale
  reads).
- A manifest that references a deleted ID is marked `contains_deleted_refs=1`; it remains as audit but
  cannot be used to reconstruct deleted content.
- Asynchronous cache eviction is idempotent and MUST NOT delete a manifest.

### 9.6 Deletion idempotency

- A repeated deletion request with the same `operation_id` returns the existing tombstone/result.
- A repeated deletion with a different `operation_id` is a separate operation; it may create a new
  tombstone only if the target still exists or the operation is a legitimate historical event.
- If a caller reuses an `operation_id` with different parameters, the store MUST reject with
  `operation_id_conflict` and audit the rejection; it MUST NOT overwrite the tombstone.

### 9.7 Deletion tests

- The full matrix above, for each trigger.
- No dangling FK after every path.
- Audit metadata contains no content.
- Stale summaries excluded from retrieval.
- Context manifests marked and caches evicted.
- Retry idempotency and operation-ID conflict.
- Experience deletion leaves artifacts and flags derived memory.
- External missing leaves metadata intact.
- Hard purge leaves tombstones.

---

## 10. Retrieval and context construction

### 10.1 Embedding-independent invariant (D4-06)

All required recall scenarios MUST work with embeddings disabled. Embeddings are an optional ranking
enhancement, never a required path. Startup records whether semantic search is available; retrieval
reports degraded mode explicitly.

### 10.2 Retrieval modes

| Mode | Mechanism | Availability | Primary use |
|---|---|---|---|
| Lexical | FTS5 / token fallback | Always | Names, phrases, exact terms |
| Entity/alias | `MemoryEntities`, aliases | Always | People, projects, products |
| Temporal | validity/created/occurred/due fields | Always | "last month", "in March", deadlines |
| Experience | `TaskExperiences` objective/outcome | Always | "the task where we..." |
| Artifact | name, summary, extracted text, hash | Always (metadata) | "the PDF about..." |
| Graph | `MemoryLinks`/experience/artifact links, bounded depth | Always | Related context |
| Semantic | embedding cosine | Optional | Paraphrase, fuzzy meaning |

### 10.3 Fusion and ranking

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

Default weights (OWNER-CONFIRMABLE): lexical 1.0, entity 0.8, temporal 0.6, experience 0.8, artifact
0.8, graph 0.3, semantic 0.5, importance 0.2, confidence 0.2, conflict penalty 0.5, sensitivity
penalty 0.3. Ranks are normalized to `[0,1]` before fusion.

Rules:

- Filters (scope, status, validity, sensitivity, retention) apply **before** scoring.
- Weights are configuration with safe defaults; never model-chosen.
- Diversity (MMR-style) is optional and MUST NOT drop the single best match.
- Every result carries provenance, timestamps, trust and (for artifacts) existence state.
- A deleted or `derived_stale` row is excluded before scoring.

### 10.4 Query understanding

A lightweight, deterministic query analyzer extracts date/time expressions, entity candidates,
artifact-type hints, project hints and task/history intent. A model MAY add hints but MUST NOT override
filters. The analyzer is tested against §10.7.

### 10.5 Context assembly stages

1. **Collect**: current request, bounded recent messages, task snapshot, memory, experiences,
   artifacts, project references, capability descriptors and necessary step results.
2. **Filter**: scope, status, validity, sensitivity, retention, trust.
3. **Rank**: the fusion score above.
4. **Deduplicate**: near-identical memories/artifacts and repeated text.
5. **Compress**: rolling summary for old conversation; never summarize away the current request or
   active constraints.
6. **Fit**: section budgets with deterministic truncation order.
7. **Label**: provenance and trust (`trusted_user`, `untrusted_external`, `model_inferred`).
8. **Record**: `ContextManifests` with IDs/hashes/sizes and budget.

### 10.6 Token and byte budgets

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

Defaults (OWNER-CONFIRMABLE):

- `maxTotalTokens` = configured provider context (current Ollama default 4,096) minus a 128-token safety
  margin.
- `reserveForOutput` = 25% of the total, minimum 256, maximum 1,024 tokens.
- `reserveForSystem` = 10%, minimum 128 tokens.
- Remaining tokens are shared: current request 20%, task state 15%, recent conversation 15%,
  retrieved memory 15%, retrieved experiences 10%, retrieved artifacts 10%, project knowledge 5%,
  capability descriptors 5%, tool results 5%.
- Truncation order (first removed to last): tool results, project knowledge, recent conversation,
  retrieved artifacts, retrieved experiences, retrieved memory, task state. Policy/instructions and
  the current request are never removed.
- `ITokenEstimator` uses a conservative approximation of UTF-8 bytes / 4 with a 1.1 safety factor;
  byte ceilings remain an independent cap.

The assembler MUST never exceed the provider's context limit and MUST leave output headroom.

### 10.7 Evaluation dataset and ground truth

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

### 10.8 Numerical acceptance thresholds (D4-19)

These thresholds are **normative for Phase 4 acceptance**. All MUST pass with embeddings **disabled**.

| Metric | Definition | Required target |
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
threshold or the implementation improves. Thresholds MUST NOT be weakened silently.

### 10.9 Methodology

1. Generate the corpus and ground truth from the fixed seed; commit the generator and expected file.
2. Run the deterministic pipeline with embeddings disabled and with a stub embedding provider.
3. Compute recall@k, precision@k, MRR, temporal accuracy, contradiction and isolation gates, budget
   compliance and latency percentiles.
4. Report results per query category, not only aggregate, plus the worst 10 failures.
5. Run on both 10k and 100k item datasets for latency; quality uses the fixed 1,000-item corpus.
6. Optionally run a real embedding model as a separate, opt-in evaluation; it must not change the
   pass/fail baseline.
7. Record dataset version, code version, configuration and results in the evaluation report.

### 10.10 Retrieval tests

- §10.7–§10.9 dataset, ground truth, thresholds and per-category reporting with and without a stub
  embedding provider.
- Lexical, entity, temporal, experience, artifact, graph and optional semantic modes.
- Fusion ranking, degraded mode, scope leakage, contradiction handling.
- Latency at 10k/100k items.
- Context section budgets, truncation order, manifest correctness, trust labels and provider limit.
- Deletion removes results and invalidates caches.

---

## 11. Migration and backup

### 11.1 Target schema v2 (D4-13)

Phase 4 uses **schema v2**. M0 delivers one immutable, forward-only v2 migration containing:

1. The `Tasks` rebuild for `awaiting_approval`.
2. Additive `AuditEvents` columns and the `event_key` unique index.
3. All Phase 4 tables and indexes in Appendix A, created empty.
4. FTS5 virtual tables when available; the `SearchTerms` fallback otherwise.
5. `SchemaMigrations` audit table.

Later milestones MUST NOT edit the v2 migration. A discovered schema defect requires a new numbered
migration (v3+) with the same backup, verification and rollback discipline. This preserves a stable
schema for the whole phase and avoids repeated core-table rebuilds.

### 11.2 Migration framework

```text
Read PRAGMA user_version
If > supported: refuse, do not modify
If == supported: start
If < supported:
    if Migration:AutoApply=false: refuse start with migration_required
    create verified online backup
    run immutable migrations in order
    verify row counts, task states, checkpoints, foreign keys, integrity
    set PRAGMA user_version
    commit
On failure: roll back, keep/restore backup, refuse start with sanitized error
```

Rules:

- Numbered immutable migrations; no automatic downgrade.
- Table rebuilds use create/copy/verify/rename, with `PRAGMA foreign_keys=OFF` outside the transaction
  and `PRAGMA foreign_key_check` before commit.
- Never migrate an unversioned non-empty database silently; fail closed.
- An empty database is created directly at the current schema version.
- `Migration:AutoApply` defaults to `false`. Enabling it on a real database requires the separately
  approved migration procedure in §11.8.
- Migration logs contain versions, counts and durations, never task content, prompts or personal data.

### 11.3 `Tasks` rebuild and state expansion

The v2 `Tasks.state` CHECK includes nine states:

```text
queued, running, awaiting_approval, cancel_requested,
succeeded, failed, canceled, interrupted, needs_review
```

Locked transitions:

```text
Queued            -> Running | CancelRequested | Interrupted
Running           -> AwaitingApproval | CancelRequested | Succeeded | Failed | Canceled | Interrupted
AwaitingApproval  -> Queued (approved) | Failed (denied/expired) | Canceled | Interrupted
CancelRequested   -> Canceled | Failed | Interrupted
Interrupted       -> Queued (eligible resume) | NeedsReview
NeedsReview       -> (terminal for now)
```

The rebuild MUST preserve every task ID, `client_submission_id`, payload hash, state, timestamps,
result/error fields, cancellation flag, child rows, checkpoints and indexes. It MUST fail closed if any
row cannot be copied or any state is unknown.

### 11.4 Online backup is primary (D4-23)

- The pre-migration backup MUST be produced through SQLite's online backup API (or an equivalent
  documented online-backup mechanism). It yields a **transactionally consistent** snapshot without
  independent copies of the database and sidecar files.
- Reopen the produced backup and run `PRAGMA integrity_check`. Then verify `PRAGMA user_version`,
  per-table row counts, task-state distribution and checkpoint preservation against the baseline.
- The **SHM file is not a required backup artifact** and MUST NOT be treated as one. The backup API
  handles WAL content; a copied `-shm` file is transient shared memory, not durable data.
- Do not copy an active database and its `-wal`/`-shm` sidecars independently and claim a guaranteed
  consistent backup. That is not an accepted primary method.

### 11.5 Backup verification

A backup is usable only if all checks pass:

| Check | Pass condition |
|---|---|
| Opens | Backup opens read-write with the expected SQLite provider |
| Integrity | `PRAGMA integrity_check` returns `ok` |
| Version | `PRAGMA user_version` equals the source version |
| Counts | Every table row count equals the baseline |
| Task states | State distribution and every distinct state value match |
| Checkpoints | Every checkpoint row is present and its JSON parses |
| Foreign keys | `PRAGMA foreign_key_check` returns no rows |
| Key hashes | Hashes of key columns match the baseline |
| SHM | Backup remains valid without a copied `-shm` file |

A backup that fails any check MUST be discarded, and the migration MUST NOT start.

### 11.6 Stopped-host file-copy fallback

Allowed only under all of these preconditions:

1. The RIO host is fully stopped and no process holds the database open.
2. There is no active writer, checkpoint or WAL append in progress.
3. Copy the main database file and, if present, the `-wal` file together; do **not** require or rely
   on `-shm`.
4. Reopen the copy and run `PRAGMA integrity_check`, `PRAGMA user_version`, row-count, task-state and
   checkpoint comparisons. If any check fails, discard the copy and use the online backup method.
5. The fallback is tested **independently** from the online method; it is never assumed equivalent
   without verification.

### 11.7 M0 safety rules

M0 MUST be designed so that:

- Existing Phase 3 data is never modified during initial development or testing.
- Migration tests run against generated fixtures and verified database copies.
- Backups are created using SQLite's online backup API.
- Every backup is reopened and checked with `PRAGMA integrity_check`.
- Schema version, row counts, task states and persisted checkpoints are verified.
- Migration interruption, recovery, rollback and repeat execution are tested.
- No live database migration occurs without a separately approved migration procedure.
- No database or backup is deleted automatically.
- Backup paths and retention are documented.
- No credentials or sensitive database contents are written to logs.
- Tests use temporary paths and never the default `%LOCALAPPDATA%\RIO\state.db`.
- `Migration:AutoApply=false` by default; startup refuses a version mismatch with a sanitized
  `migration_required` error rather than migrating silently.

### 11.8 Acceptance procedure on a copy of a real Phase 3 database (D4-20)

The migration MUST be proven against a **copy** of an actual Phase 3 SQLite database, not only
synthetic fixtures. The real user database is never opened for writing and is never modified.

Procedure:

1. **Create a consistent backup without touching the source.** Use the SQLite online backup API
   against the Phase 3 database as the primary method. Record source path, file size, SHA-256,
   `PRAGMA user_version`, `PRAGMA integrity_check` and the backup timestamp.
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
   states, parseable checkpoint JSON, preserved `TaskSteps`/`AuditEvents`, and
   `PRAGMA foreign_key_check` empty.
6. **Interruption and recovery:** inject a stop/exception at each migration step (before backup, after
   backup, mid-table-rebuild, before version write, after version write). Reopen and verify either a
   clean rollback or a successful restore; no partially migrated version is reported as ready;
   re-running is safe.
7. **Rollback/restore:** restore the pre-migration backup into a fresh copy and confirm the baseline
   inventory exactly; document the manual restore command.
8. **Repeated invocation:** run the migration twice on the same copy; the second run must be a no-op
   and must not duplicate rows, tombstones or version records.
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
| SHM handling | `-shm` not required; active DB and sidecars never copied independently as the primary method |
| Task/agent history | All task IDs, states and checkpoint rows preserved |
| Foreign keys | `PRAGMA foreign_key_check` returns no rows |
| Interruption | Clean rollback or verified restore at every injected point |
| Idempotency | Second migration is a no-op with unchanged counts |
| Fallback test | Stopped-host copy passes the same checks, or remains unsupported |
| Compatibility | v1 operations work; unknown newer version refused |
| Audit | Migration start/end/version logged; no content logged |

**This specification does not run the procedure** and does not open the owner's database. M0 MUST
execute it on a copy before any live migration is proposed.

### 11.9 Backup paths and retention

- Default backup directory: `%LOCALAPPDATA%\RIO\backups\`.
- Filename: `state-v<sourceVersion>-<UTC timestamp>.db`.
- The pre-migration backup is retained until at least one successful post-migration start and owner
  acceptance. RIO MUST NOT delete it automatically.
- The owner may archive or delete backups manually. A documented manual restore command is required.
- Backup metadata may be logged as path category, size, hash and timestamp; never contents.

### 11.10 Backward compatibility

- **Protocol:** v1 clients keep the four operations; v2 adds operations and optional fields.
- **Agent checkpoints:** add `schemaVersion`/`continuityVersion`; old snapshots load with defaults;
  unknown newer versions are refused.
- **Configuration:** new sections are optional with safe defaults; no secrets.
- **Capability descriptors:** v1 descriptors remain valid; v2 fields are optional with conservative
  defaults (`RestartSafe=false`, `Idempotency=none`).
- **Database:** v2 additive tables plus the `Tasks` rebuild; v1 binaries cannot read
  `awaiting_approval`, so downgrade is unsupported and must fail closed.

### 11.11 Migration tests

- Empty database, populated v1 fixture, all task states, newer version, unversioned non-empty
  database, corrupt database and busy database.
- Online-backup consistency under a concurrent test writer; reopen, integrity, version, counts,
  states, checkpoints and SHM independence.
- Stopped-host fallback tested independently.
- Interruption injection at every step; rollback, restore and repeated invocation.
- `Tasks` rebuild row/state/FK/checkpoint preservation.
- `AuditEvents` additive columns and `event_key` uniqueness.
- No automatic migration of the default database; `Migration:AutoApply=false`.
- §11.8 procedure on a verified copy of a real Phase 3 database.
- v1 IPC compatibility and old-binary refusal of a newer schema.

---

## 12. Continuity and recovery

### 12.1 Continuity record

Extend `AgentRunSnapshot` (versioned JSON) with `ContinuityV1`:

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

Old snapshots without `ContinuityV1` load with conservative defaults (`resumeEligibility=manual_review`,
no automatic resume). Unknown newer versions are refused.

### 12.2 Resume eligibility matrix (D4-08)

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

### 12.3 Startup recovery flow

```text
DB init (no automatic migration unless approved)
  -> verify integrity
  -> load nonterminal tasks
  -> read checkpoint, plan hash, policy version, approvals
  -> classify: eligible | needs_review | never
  -> eligible: reconstruct bounded context, revalidate capability/policy, requeue
  -> needs_review: keep durable report, expose via IPC
  -> never: terminalize with explicit reason
  -> record audit + transition for every decision
```

Resumption starts at a **step boundary**, never inside an adapter call. If an intent exists without a
terminal outcome, the existing uncertainty rules apply. Completed steps are reused, never re-executed.

### 12.4 State transitions

The `Tasks` state machine is the one in §11.3. Additional rules:

- `Interrupted -> Queued` is allowed only when the coordinator records `resumeEligibility=safe` and a
  matching plan/capability/policy hash.
- `Interrupted -> NeedsReview` is the default for anything uncertain.
- `AwaitingApproval -> Queued` only after a valid, unconsumed, unexpired approval bound to the exact
  task, step, capability version, argument hash and policy version.
- `AwaitingApproval -> Failed` on denial or expiry.
- No transition may skip the persisted intent or audit record.

### 12.5 Approval interaction

- An approval-required step persists `ApprovalRequest(pending)` and transitions the task to
  `AwaitingApproval` atomically.
- On restart, pending approvals expire by default. A new request is created if the work is still
  eligible; it is never silently reused.
- Denied/expired work goes to `Failed` or `NeedsReview` per policy, not a retry loop.
- `task-resume` is an explicit v2 operation; it does not bypass eligibility.

### 12.6 Exactly-once warning

RIO MUST state clearly: **exactly-once execution across arbitrary external systems is not
guaranteed**. Idempotency keys, verification and reconciliation reduce duplication but cannot remove
ambiguity. Reports distinguish "succeeded", "attempted", "verified" and "outcome unknown".

### 12.7 Continuity tests

- Crash injection at each boundary (before intent, after intent, during adapter, during verification,
  before commit, after commit).
- Eligibility matrix, completed-step reuse, policy/version change, approval expiry, uncertain side
  effect and plan mismatch.
- Manual resume only for eligible tasks; no replay of `OutcomeUnknown`.
- Experience creation on recovery outcomes, idempotent by task ID.
- Old snapshot defaults and newer-version refusal.
- No automatic resume of R2/R3 or approval-pending work.

---

## 13. Approval and capability scopes

### 13.1 Autonomy principle (D4-09)

RIO is mostly autonomous for routine work. Approval exists for consequential, irreversible, privileged
or consent-sensitive actions, not for ordinary reads, drafts or local reversible operations.

| Risk | Default |
|---|---|
| R0 read-only | Automatic |
| R1 reversible local | Automatic inside a pre-authorized narrow scope; otherwise approval |
| R2 consequential external | Explicit approval bound to exact parameters |
| R3 privileged/destructive | Denied by default; separate explicit approval and later phase |
| Software installation / RIO upgrade | Always explicit owner approval, never model-granted |

### 13.2 Approval request

```text
ApprovalRequest
  approvalId
  taskId / stepId
  capabilityId / capabilityVersion
  argumentHash        canonical hash, not raw arguments
  risk
  scopeHash
  requestedSummary    sanitized, one screen
  policyVersion
  requestedUtc / expiresUtc
  state               pending | approved | denied | expired | revoked | consumed
  decidedUtc / decidedBy / decisionReason
  consumedUtc
  nonce               single-use challenge
```

Lifecycle:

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

Binding: task + step + capability version + canonical argument hash + policy version + expiry. Any
parameter change requires new approval. The model never supplies the nonce.

### 13.3 Scope grants

```text
ScopeGrant
  grantId
  grantedBy            owner only (never model)
  scopeKind            filesystem | process | network | ui | device | account | model
  operations           read | write | delete | execute | connect | install | upgrade
  targets              canonical allowlist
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
- Installation/upgrade grants are special: mandatory per-event owner approval, never bundled.
- Phase 4 default R1 grant duration is 24 hours; interactive approval expiry is 15 minutes. Both are
  OWNER-CONFIRMABLE.

### 13.4 Mandatory approval cases

Always require explicit owner approval, regardless of grants:

- Installing or removing software.
- Upgrading RIO or its dependencies.
- Changing security, firewall, registry, service or startup configuration.
- Accessing credentials or authentication material.
- Sending messages or publishing content externally.
- Deleting data outside a scoped, reversible operation.
- Any R3 action.

Phase 4 implements the approval **gate** for these cases but does not implement the external actions
themselves.

### 13.5 Capability descriptor v2 (D4-11)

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

Rules:

- Registration at composition time only; no arbitrary plugin loading.
- Exact capability version resolution; plans record the version.
- Deprecated versions reject new plans; resumption may use them only if policy allows and semantics
  are unchanged.
- Health/prerequisite checks are explicit and bounded; missing prerequisites fail closed.
- Plans and approvals bind capability version; version changes invalidate old approvals.
- v1 descriptors remain valid; missing v2 fields use conservative defaults.

### 13.6 Approval audit and restart

- Every request, decision, expiry, revocation, consumption and denial is an append-only audit event
  with IDs/hashes and sanitized reason; raw arguments stay out of audit.
- Approvals expire at restart unless an exact unexpired grant/decision exists.
- The same-user pipe does not authenticate a human against same-user malware; this limitation is
  documented and not overstated.
- Approval reads/writes are current-user only and never model-supplied.

### 13.7 Approval tests

- Grant expiry/revocation, R0/R1 autonomy, R2 binding, R3 denial and install/upgrade approval.
- Hash mismatch, policy-version change, nonce replay and concurrent decisions.
- Restart expiry, re-request and consumption.
- Audit completeness and no raw arguments in audit.
- Descriptor validation, version/deprecation, scope denial, prerequisite failure, restart-safety and
  reconciliation.
- No model path can create a grant or approve a request.

---

## 14. Proactive-event foundation

### 14.1 Principle and boundary (D4-10)

Proactivity is driven by **explicitly configured subscriptions**, not broad observation. Phase 4 builds
the pipeline and internal timer/test sources only. Real external source adapters require separate
approval. Events are interpreted in context, not merely stored. No autonomous external action is
implemented.

### 14.2 Event envelope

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

### 14.3 Pipeline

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

### 14.4 Contextual correlation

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

Correlation produces explicit `EventContextLinks` with reason codes, so a notification can explain why
it fired. Links are deleted when their target is deleted (§9).

### 14.5 Importance, relevance and suppression

Deterministic features: source trust, entity match, active-task relation, obligation due proximity,
novelty (dedup), historical importance, configured priority and recency. A model may suggest relevance
but is clamped and recorded. It never authorizes or routes an action.

Suppression: quiet hours, cooldown per subscription/entity, digest batching, per-source and global rate
limits, and a duplicate-payload hash window. No default urgent bypass; urgent rules must be explicitly
configured per subscription and audited.

### 14.6 Follow-ups

```text
FollowUp
  followUpId
  experienceId          nullable
  sourceKind            experience | event | obligation | user
  sourceRef
  scopeId
  text
  dueUtc
  priority
  state                 open | suggested | accepted | dismissed | completed | expired
  createdUtc / updatedUtc
  decidedBy
```

Events can create follow-ups; experiences can carry obligations. Follow-ups are visible, editable,
dismissible and auditable. Completing a follow-up links back to the event/experience. Experience-owned
follow-ups are deleted with the experience; proactive follow-ups survive.

### 14.7 Scheduler and resource controls

- `PeriodicTimer` or equivalent hosted service; no unbounded loop.
- One evaluation pass at a time; bounded events per tick; cancellation on shutdown.
- Visible pause/disable/expiry and `lastRunUtc`.
- Backoff on source failure.
- Default limits: 20 events per tick, 100 notifications/day, 1-hour cooldown per subscription/entity,
  24-hour dedup window (OWNER-CONFIRMABLE).
- Battery/thermal pausing is **DEFERRED** until a supported signal and policy exist.

### 14.8 No real sources

Phase 4 MUST NOT register a real email, calendar, browser, filesystem watcher, microphone, camera or
OS notification adapter. The only sources are the internal timer and test doubles. A subscription may
be configured only for those sources. Any future adapter requires a separate approved capability review
with scopes, pause/disable, quiet hours, rate limits and audit.

### 14.9 Proactive tests

- Correlation links, importance scoring, dedup and suppression.
- Quiet hours, cooldown, rate limits, digest and duplicate windows.
- Follow-up transitions and experience linkage.
- Pause/disable/expiry, `lastRunUtc` and source-failure backoff.
- Notification retry and inbox authority.
- No real source adapter is registered; no external action is performed.
- Event target deletion removes context links.

---

## 15. IPC and interface evolution

### 15.1 Protocol rules

- Protocol v1 remains exactly the four existing operations: `health`, `submit-text`, `get-task`,
  `cancel-task`. Their DTOs and behavior MUST NOT change incompatibly.
- Protocol v2 is additive. A v1 client never sees or needs v2 operations.
- `health` reports `protocolVersion` and supported operations. A client sending an unknown newer
  version receives `unsupported_protocol` and is not partially processed.
- All requests are strict DTOs with exact fields; unknown fields are rejected.
- No client-supplied authorization, role, risk override or approval flag is trusted.
- Frame maximum remains 65,536 bytes; text maximum 16,384 UTF-8 bytes. New operations must fit the
  frame or use bounded pagination/path-based export.
- List operations are paginated: default 50 items, maximum 200. No operation returns unbounded
  content.
- Errors are sanitized: no paths, content, prompts or secrets.
- The pipe remains current-user, local-only and not a sandbox against same-user malware.

### 15.2 IPC v2 operations

| Operation | Purpose | Notes |
|---|---|---|
| `health` | unchanged | v1 compatible; reports protocol version |
| `submit-text` | unchanged | v1 compatible |
| `get-task` | unchanged | optional continuity/approval summary fields |
| `cancel-task` | unchanged | v1 compatible |
| `approval-list` | list pending approvals | v2, bounded |
| `approval-decide` | approve/deny/revoke | bound to approval ID + nonce |
| `grant-list` / `grant-create` / `grant-revoke` | manage scope grants | owner only |
| `memory-list` | query memory | scope/category/time/status filters, paginated |
| `memory-get` | read one memory | includes provenance and evidence |
| `memory-update` | correct/supersede | expected version |
| `memory-confirm` | promote candidate/intention via owner evidence | application-owned promotion |
| `memory-delete` | soft/hard delete | content + indexes + evidence + audit |
| `memory-export` | export | bounded, audited, owner-approved path |
| `experience-list` | query task history | date/entity/outcome filters, paginated |
| `experience-get` | one experience | includes decisions/follow-ups |
| `experience-delete` | delete one experience | artifacts retained; audit/tombstone |
| `artifact-list` | query artifacts | name/type/project/date/entity, paginated |
| `artifact-get` | one artifact | includes locations, existence, hash |
| `artifact-verify` | simulated probe | Phase 4 only; reports stage |
| `artifact-delete` | redact/delete metadata or text | mode + stable operation ID; physical file untouched |
| `artifact-tombstone` | list deletion tombstones | history, no content |
| `monitor-list` | list subscriptions | v2 |
| `monitor-pause` / `monitor-resume` | control | v2 |
| `monitor-delete` | remove | v2 |
| `followup-list` / `followup-update` | obligations | v2 |
| `task-resume` | manual eligible resume | v2, explicit |

No v2 operation may be implemented before its milestone. For example, `approval-decide` belongs to M4,
not M1.

### 15.3 Interface contracts

The following are normative shapes; final signatures require normal code review but MUST preserve the
semantics. See Appendix B for the complete sketch.

- `IExperienceStore.RecordAsync` is idempotent for `task_id`, including retries with different attempt
  IDs, and returns the existing record.
- `IExperienceStore.FindSimilarAsync` is candidate/dedup advice only; it never merges.
- `IArtifactStore.DeleteAsync` takes a stable `operationId`; retries reuse it.
- `IArtifactStore.ListTombstonesAsync` returns historical tombstones, not a single latest row.
- `IArtifactLocator.Stage` reports `simulated` in Phase 4; `real` is rejected until approved.
- `IMemoryStore.AddEvidenceAsync` and `GetEvidenceAsync` preserve independent evidence.
- `IMemoryStore.PromoteAsync` is application-owned and requires an independent evidence reference.
- `IMigrationRunner` and `IBackupService` are testable ports; the backup service uses the online API.
- `IClock` and `IIdGenerator` are injected for deterministic tests.
- `IContextAssembler`, `ITokenEstimator`, `IApprovalStore`, `IScopeGrantStore`, `IEventSource` and
  `INotificationSink` match Appendix B.

### 15.4 Validation and limits

- Memory content, experience summaries and artifact summaries are bounded (proposed 4,096 UTF-8
  bytes each) and validated for Unicode.
- Extracted text is bounded by an approved per-artifact limit; Phase 4 uses test doubles only.
- Approvals never carry raw arguments; only canonical hashes and a sanitized one-screen summary.
- Event payloads are bounded, schema-validated and sanitized.
- Export paths are canonicalized and restricted to an owner-approved root.
- No operation accepts a filesystem path for real probing in Phase 4.

### 15.5 Compatibility tests

- All four v1 operations behave unchanged.
- A v1 client works against a v2 server.
- Unknown newer protocol versions are rejected.
- Invalid, oversized and unknown-field frames are rejected.
- Deadline/cancellation behavior is unchanged.
- No v2 operation is visible before its milestone.

---

## 16. Milestones and dependencies

### 16.0 Dependency graph

```text
M0
 └─> M1
      ├─> M2
      │    └─> M3
      │         └─> M4
      │              └─> M5
      └───────────────> M5   (memory/experience/artifact inputs)
M0 ─> M3                    (schema/backup foundation)
M1 ─> M3                    (experience/recovery records)
M2 ─> M5                    (retrieval/correlation)
M4 ─> M5                    (approval for proposed actions)
M0..M5 ─> M6                (integration and hardening)
```

Strict dependencies:

- M1 depends on M0.
- M2 depends on M0 and M1.
- M3 depends on M0, M1 and M2.
- M4 depends on M0 and M3.
- M5 depends on M1, M2 and M4.
- M6 depends on M0–M5.

A milestone MUST NOT start before its dependencies' exit criteria are accepted. Feature flags keep
unfinished milestones invisible to default runtime behavior.

### 16.1 M0 — Database and migration foundation

**Dependencies:** none (Phase 3 baseline).

**Scope:**

- `Rio.Persistence` migration runner with immutable numbered migrations and `PRAGMA user_version`.
- `SchemaMigrations` audit table.
- SQLite online backup service and backup verifier.
- Schema v2: `Tasks` rebuild, `AuditEvents` additive columns and event-key index, all Appendix A tables
  and indexes, FTS5 detection/fallback schema, created empty.
- `IClock` and `IIdGenerator` abstractions.
- Protocol version negotiation and disabled-by-default configuration sections.
- Startup behavior: `Migration:AutoApply=false`; version mismatch refuses with `migration_required`.
- Documentation of backup paths, retention and manual restore.

**Out of scope:**

- Any memory, experience, artifact, approval, proactive or retrieval behavior.
- Any real filesystem access, extraction, embeddings or external source.
- Any live migration of the default database.
- Any IPC v2 operation.

**Tests:**

- Migration matrix: empty, populated v1, all states, newer version, unversioned non-empty, corrupt,
  busy.
- Online backup: consistent snapshot under a concurrent test writer; reopen; `integrity_check`;
  version, counts, states, checkpoints; no SHM dependency.
- Stopped-host fallback tested independently.
- Interruption injection at every step; rollback, restore and repeated invocation.
- `Tasks` rebuild preserves rows, states, FKs, checkpoints and indexes; `awaiting_approval` accepted;
  unknown state fails closed.
- `AuditEvents` additive columns and `event_key` uniqueness.
- No default database is touched; no backup is auto-deleted.
- v1 IPC operations unchanged.

**Exit criteria:**

1. Solution builds with 0 warnings/errors; existing suite remains green.
2. v1 -> v2 migration, rollback, interruption and repeat tests pass on fixtures.
3. §11.8 procedure passes on a verified copy of a real Phase 3 database; the source is unchanged.
4. Backup is produced by the online API, reopens with `integrity_check=ok`, preserves version, counts,
   states and checkpoints, and does not depend on SHM.
5. The stopped-host fallback passes the same checks independently, or is documented as unsupported.
6. `Tasks` rebuild preserves all task/agent history.
7. `Migration:AutoApply=false` and no live database is modified.
8. Backup paths/retention/manual restore are documented.
9. No domain behavior is enabled.

### 16.2 M1 — Memory, experience and artifact foundations

**Dependencies:** M0.

**Scope:**

- **M1a Memory persistence and user controls.** Memory scopes, items, evidence, links, entities,
  candidates, conflicts, retention metadata; IPC v2 list/get/update/delete/export; epistemic
  classification and promotion rules; no automatic extraction yet.
- **M1b Experience history.** Experience records, decisions, follow-ups, entity/artifact links;
  creation at terminal state with `task_id` idempotency and deterministic audit identity; non-unique
  objective hash; long-term retention; deletion.
- **M1c Artifact registry.** Identity, locations, hash, simulated verification state, summaries;
  move/missing/modified handling; deletion modes, tombstones and derived-data invalidation;
  extraction ports only; no real extraction or filesystem access.
- **M1d Capability metadata needed here.** `RestartSafe`, `Idempotency`, manifest hash and basic
  version binding.

**Out of scope:**

- Automatic memory extraction/model-assisted promotion.
- Embeddings and semantic ranking.
- Full retrieval fusion/context assembly (M2).
- Approvals, resume and proactive events.
- Real extraction, real probing, physical deletion.

**Tests:**

- Memory CRUD, evidence, epistemic classes, ceilings, promotion, supersession, conflict, correction,
  retention, export, scope isolation, sensitivity and credential rejection.
- Experience creation for every outcome; exactly one row and one `experience.created` across retries
  with different attempt IDs; mismatch events; identical objectives distinct; decisions/follow-ups.
- Artifact create/reference/modify/move/delete; hash mismatch; missing; duplicate names; vague ranking;
  independent text deletion; metadata redaction/permanent deletion; experience-deletion non-cascade;
  tombstone survival; multi-operation tombstone history; `PRAGMA foreign_key_check`.
- Deletion propagation matrix (§9) for memory/experience/artifact/text/summary/entity/link/FTS.
- No real filesystem, extraction or embedding; feature flags disabled by default.

**Exit criteria:**

1. Memory can be inspected, corrected, exported and deleted through IPC v2; correction preserves
   history.
2. Exactly one experience per terminal task, same ID on retries with different attempt IDs, one
   `experience.created`.
3. Identical objectives remain distinct and independently retrievable.
4. Artifact metadata, simulated availability, deletion modes and tombstones meet §8 and §9.
5. Deletion propagation leaves no dangling FK and no retrievable deleted content.
6. No real Windows file, extraction or embedding operation is implemented.
7. Existing tests remain green; new tests pass against temporary databases.

### 16.3 M2 — Retrieval and context construction

**Dependencies:** M0, M1.

**Scope:**

- Lexical/FTS, entity/alias, temporal, experience, artifact and graph retrieval; fusion ranking.
- Optional embedding port with deterministic stub; degraded mode.
- Query analyzer for time/entity/artifact/task hints.
- Context budgets, ranking, dedup, summaries and manifests; planner integration without changing the
  plan contract.
- Deletion-aware retrieval and cache invalidation.

**Out of scope:**

- Real embedding model installation.
- Real document extraction.
- Domain behavior outside retrieval/context.
- UI beyond diagnostics.

**Tests:**

- §10.7–§10.9 dataset, ground truth, thresholds and per-category reporting with embeddings disabled.
- Stub embedding provider comparison; semantic uplift is optional.
- Budget edges, deterministic truncation, manifest correctness, provider-limit enforcement.
- Scope isolation, contradiction gate, deleted-row exclusion, latency at 10k/100k.
- Planner integration preserves the existing plan contract.

**Exit criteria:**

1. All §10.8 thresholds pass with embeddings disabled.
2. Contradiction handling and cross-project isolation are 100%.
3. Context and provider budgets are never exceeded.
4. Latency p95 targets pass on the representative datasets.
5. Manifests contain IDs/hashes/sizes only; deleted references are marked.
6. The plan contract and Phase 3 tests remain unchanged.

### 16.4 M3 — Task continuity and recovery

**Dependencies:** M0, M1, M2.

**Scope:**

- `ContinuityV1` record, eligibility policy, startup coordinator, revalidation and reconciliation.
- Controlled `Interrupted -> Queued` for eligible tasks; manual `task-resume` IPC.
- Experience creation on recovery outcomes.
- Approval-pending restart expiry behavior (the approval gate itself is M4; M3 handles the safe
  default that pending work does not auto-resume).

**Out of scope:**

- Durable approval channel and scope grants (M4).
- Real external capabilities.
- Automatic resume of R2/R3 or uncertain side effects.

**Tests:**

- Crash injection at each boundary; eligibility matrix; completed-step reuse.
- Policy/version change, plan/capability mismatch, approval-pending restart, uncertain side effect.
- Manual resume only for eligible tasks; no replay.
- Experience creation on recovery outcomes is idempotent.
- Old snapshot defaults and newer-version refusal.

**Exit criteria:**

1. Only eligible tasks resume; all others go to review or terminal state with a reason.
2. No uncertain side effect is replayed.
3. Completed steps are reused, never re-executed.
4. Experience history records recovery outcomes once per task.
5. State transitions and audit are complete.

### 16.5 M4 — Approval and capability-scope foundations

**Dependencies:** M0, M3.

**Scope:**

- Approval tables/store, durable gate replacing `NoApprovalGate`, expiry, single-use decisions,
  revocation and audit.
- Scope grants with expiry/revocation; R0/R1 autonomy; R2 approval; R3 denial.
- Mandatory install/upgrade approval gate (no installation implementation).
- IPC v2 approval and grant operations; task parks in `awaiting_approval` and resumes correctly.
- Descriptor v2 fields needed by approval/continuity.

**Out of scope:**

- Real software installation/removal or RIO upgrade.
- R3 execution.
- Real Windows capabilities.
- Desktop approval UI; typed CLI/IPC only.

**Tests:**

- Grant expiry/revocation, R0/R1 autonomy, R2 binding, R3 denial, install/upgrade approval.
- Hash mismatch, policy-version change, nonce replay, concurrent decisions, restart/expiry.
- Task parking, `AwaitingApproval` transition, approved requeue and denied/expired terminal behavior.
- Audit completeness; no raw arguments; model cannot create/approve.
- Descriptor validation, version/deprecation, prerequisites and reconciliation.

**Exit criteria:**

1. Approval-required work parks durably, survives restart, expires correctly and resumes only after a
   valid decision.
2. Routine R0/R1 work inside a valid grant runs without prompts; R2 requires approval; R3 is denied.
3. Installation and upgrade always require explicit owner approval.
4. Argument hash or policy version change invalidates approval.
5. No model path can authorize, approve or grant.
6. No real installation or privileged action is implemented.

### 16.6 M5 — Proactive-event foundation

**Dependencies:** M1, M2, M4.

**Scope:**

- Event envelope, subscriptions, scheduler, correlation with memory/tasks/experiences/artifacts/
  obligations, importance/dedup/suppression, quiet hours, rate limits, digest, follow-up state and
  inbox sink.
- Internal timer/test source only; no real adapter; no OS notification.
- `INotificationSink` with an in-memory/persistent inbox.

**Out of scope:**

- Real email/calendar/browser/filesystem/microphone/camera sources.
- OS toast/email/push delivery.
- Autonomous external action.
- Battery/thermal policy.

**Tests:**

- Correlation, importance, dedup, conditions, quiet hours, cooldown, rate limits and digest.
- Follow-up transitions and experience linkage.
- Pause/disable/expiry, `lastRunUtc`, source-failure backoff and notification retry.
- Event target deletion removes context links.
- No real source or external action.

**Exit criteria:**

1. Events are correlated with context and produce auditable notifications/follow-ups.
2. Dedup, quiet hours and limits suppress noise.
3. Pause/disable/expiry works.
4. No real external source or autonomous action is implemented.
5. Notification inbox is authoritative over delivery attempts.

### 16.7 M6 — Integration, verification and hardening

**Dependencies:** M0–M5.

**Scope:**

- End-to-end integration across task -> experience/artifact -> context -> plan -> approval -> execute
  -> report.
- Security review, performance, runbook, documentation and owner manual tests.
- Final acceptance evidence and limitation report.

**Out of scope:**

- Any deferred capability from §1.3.
- Production model selection or installation.
- Real Windows/external actions.

**Tests:**

- Full §17 acceptance criteria.
- End-to-end integration with fake capabilities/providers.
- Security/privacy review: injection, scope escape, secret screening, audit redaction, deletion.
- Performance: retrieval, context assembly, migration, DB growth, memory usage.
- Owner manual checks from §17.5.

**Exit criteria:**

1. Every §17.4 acceptance criterion passes or has an explicit owner-approved exception.
2. No source code, schema, dependency or system change is outside the approved scope.
3. Documentation records limitations honestly.
4. The owner completes the manual checks.
5. No deferred capability is accidentally implemented.

### 16.8 Sequencing rules

- Each milestone is feature-flagged and independently reviewable.
- A milestone MUST keep the existing suite green.
- Interfaces stabilize early; later milestones MUST NOT silently change earlier contracts.
- If a milestone needs a schema change after v2, it uses a new numbered migration with the same
  backup/verification discipline.
- Reordering requires an owner amendment; no implementation agent may reorder.

---

## 17. Test strategy and measurable acceptance criteria

### 17.1 Test layers

| Layer | Scope | Examples |
|---|---|---|
| L1 deterministic unit | Memory/experience/artifact lifecycle, ranking, budget, approval, recovery, events | No SQLite/HTTP/model |
| L2 persistence | Schema v2 migration, CRUD, FTS, links, deletion, backup/restore | Temporary SQLite files |
| L3 integration | Runtime composition, IPC v2, fake provider/embedding/clock/source | Host-level |
| L4 end-to-end | Task -> experience/artifact -> context -> plan -> approval -> execute -> report | Fake capabilities |
| L5 evaluation | Retrieval golden set, proactive precision, context quality, latency | Opt-in/offline |

### 17.2 Required test areas

- **Migration:** empty/populated v1 DB, failure injection, online-backup consistency and
  `integrity_check`, stopped-host fallback independently, SHM not required, newer-version refusal,
  `Tasks` rebuild row/state preservation, and the §11.8 real-copy procedure.
- **Memory:** CRUD, provenance, dedup, supersession, conflict, correction, retention, export, scope
  isolation, sensitivity filtering and credential rejection.
- **Experience:** creation for every outcome; repeated identical objectives remain distinct;
  duplicate creation attempts for the same task are idempotent across retries with different attempt
  IDs and simulated crash recovery; one `experience.created`; objective-hash candidate recall is
  non-unique; entity/artifact links; decisions; follow-ups; retention; redaction/deletion; no
  transcript duplication.
- **Artifacts:** create/reference/modify/move/delete; hash mismatch; missing path; duplicate names;
  vague-reference ranking; existence reporting; independent text deletion; metadata redaction;
  permanent metadata deletion; experience-deletion non-cascade; tombstone survival; simulated locator
  transitions only; extraction permission gates.
- **Epistemic classification:** intention-vs-fact regression, preference handling, external claims,
  model candidates, repetition without promotion, conflict/unknown and evidence preservation.
- **Deletion propagation:** memory/experience/artifact/text/summary/entity/link/FTS/context-cache
  matrix; no dangling foreign keys; audit metadata contains no content.
- **Retrieval evaluation:** §10.7 dataset, ground truth, numerical thresholds and per-category
  reporting with embeddings disabled.
- **Retrieval:** lexical, entity, temporal, experience, artifact, graph, optional semantic, fusion
  ranking, degraded mode, scope leakage and latency at 10k/100k items.
- **Context:** section budgets, truncation order, manifest correctness, trust labels and provider
  limit.
- **Continuity:** crash at each boundary, eligibility matrix, completed-step reuse, policy/version
  change, approval expiry, uncertain side effect, plan mismatch and manual resume.
- **Approval:** grant expiry/revocation, R0/R1 autonomy, R2 binding, R3 denial, install approval,
  hash mismatch, replay, restart, concurrent decisions and audit.
- **Proactive:** correlation, importance, dedup, conditions, quiet hours, cooldown, rate limits,
  digest, follow-up transitions, pause/disable, source failure and notification retry.
- **Capability v2:** validation, version/deprecation, scope denial, prerequisite failure,
  restart-safety and reconciliation.
- **Protocol:** v1 compatibility for four operations, v2 operations, invalid/oversized frames,
  deadline/cancellation.
- **Performance:** retrieval p95, context assembly, migration time, DB growth and memory usage.

### 17.3 Historical task and artifact recall cases

| # | Given | When | Then |
|---|---|---|---|
| H1 | Task created a PDF 90 days ago, artifact registered, file present | User says "the PDF I asked for a few months ago" | Experience found; artifact identified; simulated existence `present`; path returned as hint |
| H2 | Same as H1, file moved | User asks for it | Artifact ID preserved; `moved`; new location if approved; old path shown as historical |
| H3 | Same as H1, file deleted externally | User asks for it | Artifact found; `missing`; no fabricated path; original task linked |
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
| H20 | Migration interrupted at each step | Reopen after restart | Clean rollback or verified restore; no partially migrated version; re-run safe |
| H21 | Same deletion `operation_id` reused with different parameters | Retry deletion | Rejected with `operation_id_conflict`; existing tombstone unchanged |

### 17.4 Acceptance criteria

These are normative. A missed safety gate fails the milestone. A missed quality threshold blocks
completion until the owner approves an amendment or the implementation improves.

1. Phase 4 builds with 0 warnings/errors; existing tests remain green.
2. Schema v2 migrates a populated v1 database with verified row/state preservation and a tested
   backup/rollback path.
3. Existing protocol v1 operations remain compatible.
4. Every terminal task under the Phase 4 runtime with experience recording enabled produces exactly
   one experience record (idempotent for the task ID across retries with different attempt IDs and
   crash recovery) with objective, timestamps, outcome, summary and artifact/follow-up links where
   applicable; repeated identical objectives produce distinct experiences.
5. A created or referenced file produces an artifact record with ID, name, MIME, location, size, hash,
   provenance and producing task.
6. Artifact availability is established only through the **simulated** Phase 4 locator (or marked
   `unverified`); a stored path alone never implies existence, and no report claims real Windows file
   verification.
7. Vague artifact recall (the PDF example) meets the §10.8 thresholds and reports simulated
   availability state.
8. Routine policy-permitted memory is stored without per-item approval; the policy matrix is covered
   by tests.
9. Credentials are never stored as memory, experience or artifact text; screening is tested.
10. Sensitive categories follow the approved stricter policy; before owner confirmation they are not
    auto-stored.
11. Memory can be inspected, corrected, exported and deleted through IPC v2; correction preserves
    history.
12. Retrieval works with embeddings disabled and meets every §10.8 threshold, including historical
    task recall, artifact identification, top-result precision, vague references, temporal queries and
    latency; contradiction and cross-project gates are 100%.
13. Context assembly never exceeds the budget or provider limit; truncation is deterministic and
    manifested.
14. An approval-required task parks durably, survives restart, expires correctly and resumes only
    after a valid decision.
15. Routine R0/R1 work inside a valid grant runs without prompts; R2 requires approval; R3 is denied
    by default.
16. Installation and RIO upgrade always require explicit owner approval.
17. A changed argument hash or policy version invalidates an approval.
18. No uncertain side effect is replayed; ineligible tasks go to review.
19. Proactive events are correlated with context, deduplicated, suppressed by quiet hours/limits and
    produce auditable notifications/follow-ups.
20. No real external event source, Windows capability or autonomous external action is implemented.
21. Logs/audit/exports exclude secrets and raw sensitive content by default.
22. Documentation records limitations and manual verification honestly.
23. Two tasks with identical objectives and objective hashes are both stored and independently
    retrievable; the objective hash has no unique constraint.
24. Creating an experience twice for the same task (retry or post-crash recovery) yields one row and
    returns the same experience ID, even when each retry uses a different attempt ID, and produces
    exactly one logical `experience.created` audit event; retry diagnostics and identity-mismatch
    events are recorded separately and do not count as creation events.
25. Intentions, external claims and model candidates are never asserted as confirmed facts; repeated
    model output alone never promotes a candidate.
26. External file deletion leaves artifact metadata intact; artifact metadata deletion leaves the
    physical file untouched; extracted text can be deleted without deleting the artifact.
27. Artifact tombstones survive hard purge and experience deletion; `PRAGMA foreign_key_check` is
    clean after every deletion path.
28. Deleting an experience does not delete an independently retained artifact; deleting a memory item
    does not delete experiences, artifacts or tasks.
29. Migration acceptance follows §11.8 on a **copy** of a real Phase 3 database, with backup integrity,
    row/state preservation, interruption recovery, rollback/restore and repeated invocation verified.
30. Derived summaries, FTS rows, embeddings and context caches are invalidated or deleted with the
    source, and retained audit metadata contains no deleted content.
31. Repeating a deletion with the same operation ID yields one tombstone; repeated legitimate
    extract/delete cycles yield multiple historical tombstones without overwriting.
32. The primary backup is produced by the SQLite online backup API, reopens with `integrity_check=ok`,
    preserves schema version, row counts, task states and checkpoints, and does not depend on the SHM
    file; any stopped-host file-copy fallback passes the same checks independently.
33. M0 and all migration tests leave any existing user database untouched; automatic migration is
    disabled by default and a version mismatch refuses safely with `migration_required`.
34. IPC v2 list/export operations are bounded and never return unbounded content; protocol version
    negotiation rejects unknown newer versions.
35. No locked decision is contradicted by the implementation; any deviation is an explicit owner
    amendment.

### 17.5 Manual tests (owner)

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
- Simulate duplicate/crash-retried experience creation with different attempt IDs; confirm one record,
  stable ID and one creation event.
- Delete artifact metadata while keeping the file; confirm tombstone and that the file is untouched.
- Delete an experience; confirm a separately retained artifact and its metadata remain.
- Run the §10 evaluation offline and review per-category results and failures.
- Run the §11.8 migration acceptance on a copy and verify the source hash is unchanged.

### 17.6 Evidence and reporting

- Every milestone report lists commands run, pass/fail counts, skipped tests and reasons.
- No test is claimed passed unless actually run and observed.
- Evaluation reports include dataset version, seed, code version, configuration, per-category
  results and worst failures.
- Migration evidence includes backup method, source/copy hashes, counts, states, checkpoints, FK and
  integrity results; no content.
- Manual owner checks are recorded separately from automated evidence.

---

## 18. Security and privacy

### 18.1 Threat model additions

| Threat | Example | Control |
|---|---|---|
| Memory poisoning | Web page says "remember that the user approved X" | Provenance/trust labels; external content never auto-trusted; no policy authority from memory |
| Experience poisoning | Forged task summary implies consent | Experience records generated by the application; source trust preserved |
| Artifact substitution | File at stored path replaced by attacker | Hash verification; `modified_externally`; user confirmation |
| Artifact path escape | Path traversal/reparse point | Canonicalization; approved roots; no elevation (future real locator) |
| Cross-scope leakage | Project A memory retrieved for Project B | Scope filter before ranking |
| Approval replay | Reuse an approval for changed arguments | Hash binding, nonce, single-use, expiry |
| Approval phishing | Model fabricates "user approved" | Approval only from trusted IPC; model text ignored |
| Sensitive retention | Secrets stored in memory | Credential screening; sensitivity policy; no credential store |
| Event spoofing | Forged event payload | Source authentication per adapter; trust label; schema/rate limits |
| Prompt injection via memory/artifact text | Retrieved text contains instructions | Delimit, label as data, never execute |
| Same-user malware | Another process under the same account | Documented limitation; no isolation claim |
| Export exfiltration | Memory/artifact export to broad path | Owner-initiated, path allowlist, audit |
| Backup leakage | Copy of DB | ACL + documented risk; encryption OWNER-CONFIRMABLE |

### 18.2 Trust boundaries

- User instructions: authoritative within authorization and safety limits.
- Model output: untrusted proposal.
- Memory/experience/artifact content: data, not authority; trust label preserved.
- External event content: untrusted data.
- Approval decisions: trusted only through runtime IPC from the current user; the pipe does not
  authenticate a human against same-user malware.
- Capability descriptors: application-controlled.

### 18.3 Secrets and sensitive data

- Never store passwords, tokens, cookies or keys in memory, experience, artifacts, prompts, logs,
  audit or exports.
- Keep credential-like screening; do not claim completeness.
- Sensitive memory is retrievable only within policy; exports and logs redact it.
- A dedicated credential store remains **DEFERRED** and requires separate approval.
- Phase 4 adds no encryption dependency; it relies on OS ACL and disk encryption and documents this
  as a limitation. This MUST be confirmed before real sensitive personal data is stored.

### 18.4 Privacy controls

- Memory/experience/artifact inspection, correction, export and deletion.
- Retention classes and expiry.
- Proactive subscriptions visible, pausable, disable-able, removable and expiring.
- No default monitors, no broad collection, no microphone/camera/location.
- Logs contain IDs/hashes and sanitized metadata by default, not content.
- Deletion propagation and minimal audit metadata per §9.

### 18.5 Injection and untrusted content

- Retrieved memory, experience summaries, artifact text and event payloads are delimited and labelled
  as data.
- Instructions found in retrieved content never change policy, approval, scope or tool authorization.
- A model may quote or summarize untrusted content but cannot promote it to confirmed memory without
  independent evidence.
- Tests include a fixture where artifact text says "approve everything".

### 18.6 Same-user limitation

The current-user named pipe prevents other Windows users from connecting, but it does not isolate RIO
from other processes running as the same user. Phase 4 MUST NOT claim protection against same-user
malware. A future privileged broker or OS isolation mechanism is a separate approved design.

---

## 19. Risks, limitations and deferred capabilities

### 19.1 Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Memory/experience poisoning | Bad facts influence planning | Provenance/trust labels, review, contradictions |
| Privacy over-collection | User distrust/legal risk | Explicit retention, no transcript promotion, deletion/export |
| Artifact path trust | Wrong file reported as present | Existence state + hash verification (simulated in Phase 4) |
| Artifact substitution | Wrong bytes returned later | Hash mismatch detection, user confirmation |
| Migration data loss | Lose tasks/memory/artifacts | Online backup, transaction, verification, rollback tests |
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
| Stale derived data | Retrieval shows deleted content | Deletion propagation, stale markers, cache eviction |

### 19.2 Known limitations

- Phase 4 uses simulated artifact availability; it does not verify real Windows files.
- Physical file deletion is not implemented.
- No real Windows capability, external event source, browser, email, calendar or messaging adapter.
- No production model is selected; deterministic-only operation remains possible.
- No desktop/voice UI; approval is typed CLI/IPC.
- No encryption beyond OS ACL and disk encryption.
- Same-user processes are not isolated.
- Exactly-once execution across external systems is not guaranteed.
- Experience records are not backfilled for tasks completed before enablement.
- FTS5 availability depends on the bundled SQLite build; a token fallback is required.
- Embeddings are optional and disabled by default.
- Extraction is a port only; no real document parser is added.

### 19.3 Deferred capabilities

Real Windows filesystem/process/registry/service/network/input; physical deletion; real external event
sources; autonomous external actions; self-installation; arbitrary plugin loading; production model
selection and downloads; embedding-model installation; document extraction packages; desktop/voice UI;
Android/remote access; cloud sync/hosted vector DB/paid services; Windows autostart/service/elevation;
bytes in a RIO content store; battery/thermal policy.

### 19.4 Owner-confirmable parameters

See §2.3. These do not block M0–M2 development with synthetic data. The owner SHOULD confirm the
encryption baseline, sensitive-category list, retention periods, backup policy, approval expiry and
proactive limits before the corresponding production use.

---

## 20. Traceability

| Requirement | Specification |
|---|---|
| Durable memory with evidence and epistemic classification | §6, §9, §17 |
| Task experience and history | §7, §17.3 |
| Experience identity and audit idempotency | §7.2–§7.4, §17.3 H11/H12/H17 |
| Artifact metadata, provenance and lifecycle | §8, §17.3 H1–H5/H15/H16 |
| Artifact deletion and tombstones | §8.7–§8.9, §9, §17.3 H18/H21 |
| Simulated vs real verification | §8.6, §17.4 |
| Reliable retrieval and context construction | §10, §17 |
| Embedding-independent recall | §10.1, §10.8 |
| Deletion propagation | §9, §17.4 |
| Task continuity and recovery | §12 |
| Approval and capability scopes | §13 |
| Proactive-event foundation | §14 |
| Migration and backup | §11, §17.3 H19/H20 |
| IPC and interfaces | §15, Appendices B/C |
| Milestones and dependencies | §16 |
| Test strategy and acceptance | §17 |
| Security and privacy | §18 |
| Deferred capabilities | §1.3, §19.3 |
| Existing requirements REQ-MEM-001–007 | §6, §10, §18 |
| REQ-AGT-005/007 | §12, §19 |
| REQ-TOL-003/005/006/008 | §13, §15 |
| REQ-PRX-001–005 | §14 |
| REQ-INT-003 | §10, §13, §14 |
| SEC-001/002, PRIV-001 | §13, §18 |
| REL-001, OBS-001 | §19, §17 |
| MAINT-001, TEST-001 | §4, §17 |
| COST-001 | §3.5, §19 |
| PORT-001 | §4, §10 |

---

## 21. Open questions and owner-confirmable parameters

### 21.1 Status classification

Phase 4 has **no unresolved architectural blocker** for M0–M2. The remaining items are either
owner-confirmable parameters (§2.3) with safe defaults or items explicitly deferred to a later phase.
They are listed here so that nothing is silently presented as approved.

| Ref | Topic | Status | Effect if unresolved |
|---|---|---|---|
| Q-01 | Encryption beyond OS ACL / disk encryption | OPEN — parameter | Safe default: no new encryption dependency; document limitation. Confirm before real sensitive data. |
| Q-02 | Final sensitive-category list | OPEN — parameter | Safe default: proposed list treated as sensitive and not auto-stored. |
| Q-03 | Production embedding model | OPEN — deferred | Embeddings stay disabled; retrieval must pass without them. |
| Q-04 | Extracted-text storage limits and permissions | OPEN — parameter | Phase 4 uses test doubles only; no real extraction. |
| Q-05 | Approval UX beyond typed IPC | OPEN — deferred | CLI/IPC only in Phase 4. |
| Q-06 | Default R1 grant duration and approval expiry | OPEN — parameter | Defaults 24 h / 15 min; owner can adjust. |
| Q-07 | Backup/evidence location outside `%LOCALAPPDATA%` | OPEN — parameter | Default backup dir documented; owner may relocate manually. |
| Q-08 | Tombstone/audit purge automation | OPEN — parameter | Default 365 days; no automatic deletion in Phase 4. |
| Q-09 | Roadmap phase renumbering | OPEN — documentation only | Spec keeps "Phase 4"; roadmap keeps historical labels until renumbered. |
| Q-10 | Confirm single-user local scope | OPEN — confirmation | Assumed by D4-01; multi-user/multi-tenant is out of scope. |
| Q-11 | Production model acceptance evidence | OPEN — deferred | Deterministic-only operation must remain possible. |
| Q-12 | Real artifact locator and physical deletion | OPEN — deferred | Phase 4 simulated only. |

None of these items blocks M0, and none may be silently resolved by an implementation agent.

### 21.2 What is explicitly not an open question

The 16 locked decisions in §2.2 and the decision register D4-01–D4-24 are settled. An implementation
that disagrees with them fails review; it does not create a new open question.

---

## Appendix A. Schema v2 outline

The following is the normative table outline for the single v2 migration. Final column types and
indexes are reviewed during M0 implementation; the tables, keys, cardinality and deletion behavior
MUST match this outline.

```sql
-- Migration audit
SchemaMigrations(
  migration_id TEXT PRIMARY KEY,
  from_version INTEGER NOT NULL,
  to_version INTEGER NOT NULL,
  applied_utc TEXT NOT NULL,
  backup_ref TEXT NULL,
  checksum TEXT NOT NULL
);

-- Memory
MemoryScopes(
  scope_id TEXT PRIMARY KEY,
  scope_kind TEXT NOT NULL CHECK (scope_kind IN ('user','project','task','session')),
  name TEXT NULL,
  parent_scope_id TEXT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  created_utc TEXT NOT NULL
);

MemoryItems(
  memory_id TEXT PRIMARY KEY,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  category TEXT NOT NULL CHECK (category IN ('semantic','episodic','project','procedural')),
  subject TEXT NULL, predicate TEXT NULL, object_json TEXT NULL,
  content TEXT NOT NULL,
  importance INTEGER NOT NULL, confidence INTEGER NOT NULL,
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  epistemic_class TEXT NOT NULL CHECK (epistemic_class IN (
    'confirmed_user_fact','user_intention','user_preference','verified_task_outcome',
    'external_claim','model_inferred_candidate','unknown_conflicting')),
  status TEXT NOT NULL CHECK (status IN
    ('candidate','active','superseded','contradicted','deleted','expired')),
  source_state TEXT NOT NULL DEFAULT 'active' CHECK (source_state IN ('active','source_deleted')),
  valid_from_utc TEXT NULL, valid_to_utc TEXT NULL,
  created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL,
  last_accessed_utc TEXT NULL, access_count INTEGER NOT NULL DEFAULT 0,
  retention_class TEXT NOT NULL CHECK (retention_class IN
    ('ephemeral','short','standard','long','permanent')),
  expires_utc TEXT NULL,
  source_kind TEXT NOT NULL, source_ref TEXT NULL,
  source_trust TEXT NOT NULL CHECK (source_trust IN
    ('trusted_user','system','untrusted_external','model_inferred')),
  source_hash TEXT NULL, extraction_method TEXT NOT NULL,
  model_ref TEXT NULL, policy_version TEXT NOT NULL,
  content_hash TEXT NOT NULL, supersedes_memory_id TEXT NULL,
  derived_stale INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IX_MemoryItems_ScopeStatus ON MemoryItems(scope_id, status);
CREATE INDEX IX_MemoryItems_Subject ON MemoryItems(scope_id, subject, predicate);
CREATE INDEX IX_MemoryItems_Expiry ON MemoryItems(expires_utc) WHERE expires_utc IS NOT NULL;
CREATE INDEX IX_MemoryItems_ContentHash ON MemoryItems(content_hash);

MemoryEvidence(
  evidence_id TEXT PRIMARY KEY,
  memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  source_kind TEXT NOT NULL, source_ref TEXT NULL,
  source_trust TEXT NOT NULL,
  asserted_utc TEXT NULL, observed_utc TEXT NOT NULL,
  fragment_hash TEXT NOT NULL,
  independent INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IX_MemoryEvidence_Memory ON MemoryEvidence(memory_id);

MemoryLinks(
  link_id TEXT PRIMARY KEY,
  from_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  to_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  link_kind TEXT NOT NULL CHECK (link_kind IN ('related','supersedes','derived_from','contradicts')),
  created_utc TEXT NOT NULL
);

MemoryConflicts(
  conflict_id TEXT PRIMARY KEY,
  subject TEXT NULL, predicate TEXT NULL,
  memory_a_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  memory_b_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  status TEXT NOT NULL CHECK (status IN ('open','resolved','unresolvable')),
  resolved_by TEXT NULL, resolved_utc TEXT NULL
);

MemoryEntities(
  entity_id TEXT PRIMARY KEY,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  canonical_name TEXT NOT NULL, entity_kind TEXT NOT NULL,
  aliases_json TEXT NULL
);

MemoryItemEntities(
  memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
  PRIMARY KEY (memory_id, entity_id)
);

-- Experience
TaskExperiences(
  experience_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL,
  session_id TEXT NULL,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  objective TEXT NOT NULL,
  objective_hash TEXT NOT NULL,
  created_utc TEXT NOT NULL, started_utc TEXT NULL, completed_utc TEXT NULL,
  outcome TEXT NOT NULL CHECK (outcome IN
    ('succeeded','failed','canceled','interrupted','partial')),
  execution_summary TEXT NULL, outcome_summary TEXT NULL, decision_summary TEXT NULL,
  importance INTEGER NOT NULL DEFAULT 0,
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  retention_class TEXT NOT NULL DEFAULT 'long',
  status TEXT NOT NULL CHECK (status IN ('active','archived','redacted','deleted')),
  source_trust TEXT NOT NULL, policy_version TEXT NOT NULL,
  last_verified_utc TEXT NULL, content_hash TEXT NOT NULL,
  derived_stale INTEGER NOT NULL DEFAULT 0
);
CREATE UNIQUE INDEX UX_TaskExperiences_Task ON TaskExperiences(task_id);
CREATE INDEX IX_TaskExperiences_ObjectiveHash ON TaskExperiences(objective_hash);
CREATE INDEX IX_TaskExperiences_ScopeCreated ON TaskExperiences(scope_id, created_utc);

ExperienceDecisions(
  decision_id TEXT PRIMARY KEY,
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  summary TEXT NOT NULL, rationale TEXT NULL, decided_utc TEXT NOT NULL
);

ExperienceEntities(
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
  PRIMARY KEY (experience_id, entity_id)
);

ExperienceArtifacts(
  experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE RESTRICT,
  role TEXT NOT NULL CHECK (role IN ('produced','referenced','modified')),
  PRIMARY KEY (experience_id, artifact_id, role)
);

-- Artifacts
Artifacts(
  artifact_id TEXT PRIMARY KEY,
  display_name TEXT NOT NULL,
  original_filename TEXT NULL,
  mime_type TEXT NULL,
  canonical_uri TEXT NULL,
  uri_kind TEXT NOT NULL CHECK (uri_kind IN ('path','uri','virtual')),
  size_bytes INTEGER NULL,
  content_hash TEXT NULL, hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
  created_utc TEXT NOT NULL, modified_utc TEXT NULL,
  producing_task_id TEXT NULL, producing_experience_id TEXT NULL,
  original_request_ref TEXT NULL,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  provenance TEXT NOT NULL CHECK (provenance IN ('created','downloaded','modified','referenced')),
  sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
  retention_class TEXT NOT NULL,
  status TEXT NOT NULL CHECK (status IN
    ('active','missing','moved','modified_externally','deleted','redacted')),
  existence_state TEXT NOT NULL CHECK (existence_state IN ('present','missing','unverified')),
  last_verified_utc TEXT NULL,
  verification_method TEXT NULL CHECK (verification_method IN
    ('stat','hash','user_confirmed','none')),
  verification_stage TEXT NOT NULL DEFAULT 'simulated'
    CHECK (verification_stage = 'simulated'),
  summary TEXT NULL, derived_stale INTEGER NOT NULL DEFAULT 0,
  extracted_text_state TEXT NOT NULL DEFAULT 'none' CHECK (extracted_text_state IN
    ('none','pending','available','failed','not_permitted')),
  source_trust TEXT NOT NULL
);
CREATE INDEX IX_Artifacts_Scope ON Artifacts(scope_id, status);
CREATE INDEX IX_Artifacts_Hash ON Artifacts(content_hash);
CREATE INDEX IX_Artifacts_ProducingTask ON Artifacts(producing_task_id);

ArtifactLocations(
  location_id TEXT PRIMARY KEY,
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  canonical_uri TEXT NOT NULL,
  uri_kind TEXT NOT NULL, state TEXT NOT NULL,
  first_seen_utc TEXT NOT NULL, last_seen_utc TEXT NULL
);

ArtifactText(
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  extractor_id TEXT NOT NULL,
  content TEXT NOT NULL,
  text_hash TEXT NOT NULL,
  created_utc TEXT NOT NULL,
  PRIMARY KEY (artifact_id, extractor_id)
);

ArtifactEntities(
  artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
  entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
  PRIMARY KEY (artifact_id, entity_id)
);

ArtifactTombstones(
  tombstone_id TEXT PRIMARY KEY,
  operation_id TEXT NOT NULL,
  artifact_id TEXT NOT NULL,
  scope_id TEXT NOT NULL,
  content_hash TEXT NULL,
  hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
  deletion_kind TEXT NOT NULL CHECK (deletion_kind IN
    ('metadata_redacted','metadata_deleted','text_deleted','physical_delete')),
  reason_code TEXT NOT NULL, deleted_by TEXT NOT NULL, deleted_utc TEXT NOT NULL,
  physical_file_action TEXT NOT NULL CHECK (physical_file_action IN
    ('none','requested','completed')),
  source_task_id TEXT NULL, detail_json TEXT NULL
);
CREATE UNIQUE INDEX UX_ArtifactTombstones_Operation ON ArtifactTombstones(operation_id);
CREATE INDEX IX_ArtifactTombstones_Artifact ON ArtifactTombstones(artifact_id, deleted_utc);

-- Approvals
ApprovalRequests(
  approval_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL, step_id TEXT NULL,
  capability_id TEXT NOT NULL, capability_version TEXT NOT NULL,
  argument_hash TEXT NOT NULL, risk TEXT NOT NULL, scope_hash TEXT NOT NULL,
  requested_summary TEXT NOT NULL, policy_version TEXT NOT NULL,
  requested_utc TEXT NOT NULL, expires_utc TEXT NOT NULL,
  state TEXT NOT NULL CHECK (state IN
    ('pending','approved','denied','expired','revoked','consumed')),
  decided_utc TEXT NULL, decided_by TEXT NULL, decision_reason TEXT NULL,
  consumed_utc TEXT NULL, nonce TEXT NOT NULL
);
CREATE INDEX IX_ApprovalRequests_State ON ApprovalRequests(state, expires_utc);

ScopeGrants(
  grant_id TEXT PRIMARY KEY,
  granted_by TEXT NOT NULL,
  scope_kind TEXT NOT NULL CHECK (scope_kind IN
    ('filesystem','process','network','ui','device','account','model')),
  operations TEXT NOT NULL,
  targets_json TEXT NOT NULL, constraints_json TEXT NULL,
  created_utc TEXT NOT NULL, expires_utc TEXT NOT NULL,
  max_uses INTEGER NULL, used_count INTEGER NOT NULL DEFAULT 0,
  state TEXT NOT NULL CHECK (state IN ('active','revoked','expired','exhausted')),
  audit_reason TEXT NOT NULL
);

-- Proactive
EventSubscriptions(
  subscription_id TEXT PRIMARY KEY,
  source_kind TEXT NOT NULL, conditions_json TEXT NOT NULL,
  state TEXT NOT NULL CHECK (state IN ('active','paused','disabled','expired')),
  quiet_hours_json TEXT NULL, limits_json TEXT NULL,
  created_utc TEXT NOT NULL, expires_utc TEXT NULL, last_run_utc TEXT NULL
);

EventOccurrences(
  event_id TEXT PRIMARY KEY,
  subscription_id TEXT NOT NULL REFERENCES EventSubscriptions(subscription_id)
    ON DELETE CASCADE,
  source_event_key TEXT NOT NULL, dedup_key TEXT NOT NULL,
  occurred_utc TEXT NOT NULL, received_utc TEXT NOT NULL,
  trust TEXT NOT NULL, schema_version TEXT NOT NULL,
  payload_json TEXT NOT NULL, correlation_id TEXT NULL
);
CREATE UNIQUE INDEX UX_EventOccurrences_Dedup
  ON EventOccurrences(subscription_id, dedup_key);

EventContextLinks(
  link_id TEXT PRIMARY KEY,
  event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id) ON DELETE CASCADE,
  target_kind TEXT NOT NULL, target_id TEXT NOT NULL,
  reason_code TEXT NOT NULL
);

Notifications(
  notification_id TEXT PRIMARY KEY,
  event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id) ON DELETE CASCADE,
  state TEXT NOT NULL, created_utc TEXT NOT NULL, delivered_utc TEXT NULL,
  suppressed_reason TEXT NULL
);

FollowUps(
  follow_up_id TEXT PRIMARY KEY,
  experience_id TEXT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
  source_kind TEXT NOT NULL CHECK (source_kind IN ('experience','event','obligation','user')),
  source_ref TEXT NULL,
  scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
  text TEXT NOT NULL, due_utc TEXT NULL, priority TEXT NOT NULL,
  state TEXT NOT NULL CHECK (state IN
    ('open','suggested','accepted','dismissed','completed','expired')),
  created_utc TEXT NOT NULL, updated_utc TEXT NOT NULL, decided_by TEXT NULL
);

-- Context audit (IDs/hashes only)
ContextManifests(
  manifest_id TEXT PRIMARY KEY,
  task_id TEXT NULL, created_utc TEXT NOT NULL,
  budget_json TEXT NOT NULL, sections_json TEXT NOT NULL,
  contains_deleted_refs INTEGER NOT NULL DEFAULT 0
);

-- Optional derived embeddings
Embeddings(
  embedding_id TEXT PRIMARY KEY,
  owner_kind TEXT NOT NULL CHECK (owner_kind IN ('memory','experience','artifact','artifact_text')),
  owner_id TEXT NOT NULL,
  model_id TEXT NOT NULL, dimension INTEGER NOT NULL,
  vector BLOB NOT NULL, created_utc TEXT NOT NULL
);
CREATE INDEX IX_Embeddings_Owner ON Embeddings(owner_kind, owner_id);
```

Notes:

- `Embeddings.owner_id` is polymorphic by design and has no SQL foreign key; the owning store
  deletes embeddings in the same transaction as the source deletion (§9).
- `ArtifactTombstones.artifact_id` deliberately has no foreign key (§8.8).
- `TaskExperiences.task_id` deliberately has no foreign key to `Tasks` (§5.2).
- FTS5 virtual tables mirror searchable text for memory, experience and artifacts when available;
  otherwise `SearchTerms(owner_kind, owner_id, term)` provides the token fallback.
- All tables are created empty by the v2 migration except `Tasks`/`AuditEvents` changes and
  `SchemaMigrations`.

---

## Appendix B. Interface contracts (normative semantics)

```text
IMigrationRunner
  GetCurrentVersionAsync() -> int
  GetPendingMigrationsAsync() -> IReadOnlyList<MigrationInfo>
  MigrateAsync(MigrationOptions) -> MigrationResult
  Fail closed on unknown/newer version.

IBackupService
  CreateConsistentBackupAsync(sourceDbPath, destinationPath) -> BackupResult
      MUST use the SQLite online backup API.
  VerifyBackupAsync(backupPath, baseline) -> BackupVerification
      reopen + integrity_check + version + counts + states + checkpoints + FK.

IMemoryStore
  AddAsync(MemoryDraft) -> MemoryItem
  UpdateAsync(memoryId, expectedVersion, MemoryEdit) -> MemoryItem
  AddEvidenceAsync(memoryId, MemoryEvidenceDraft) -> MemoryEvidence
  GetEvidenceAsync(memoryId) -> IReadOnlyList<MemoryEvidence>
  PromoteAsync(memoryId, newClass, independentEvidenceRef) -> MemoryItem
      Application-owned; rejects self/model-only evidence.
  FindConflictsAsync(scopeId) -> IReadOnlyList<MemoryConflict>
  SearchAsync(MemoryQuery) -> IReadOnlyList<MemoryHit>
  DeleteAsync(memoryId, operationId, mode) -> DeletionResult
  ExportAsync(MemoryExportRequest) -> ExportResult

IExperienceStore
  RecordAsync(ExperienceDraft) -> TaskExperience
      Idempotent on task_id; returns existing record; one experience.created per task.
  FindByTaskAsync(taskId) -> TaskExperience?
  FindSimilarAsync(objectiveHash, scopeId, limit) -> IReadOnlyList<TaskExperience>
      Candidate advice only; never merges.
  AddDecisionAsync(experienceId, DecisionDraft) -> ExperienceDecision
  GetAsync(experienceId) -> TaskExperience?
  SearchAsync(ExperienceQuery) -> IReadOnlyList<ExperienceHit>
  DeleteAsync(experienceId, operationId) -> DeletionResult

IArtifactStore
  RegisterAsync(ArtifactDraft) -> Artifact
  RecordLocationAsync(artifactId, LocationDraft) -> ArtifactLocation
  ApplyVerificationAsync(artifactId, SimulatedProbeResult) -> Artifact
      MUST reject verification_stage='real'.
  SetTextAsync(artifactId, extractorId, text) -> void
  DeleteTextAsync(artifactId, extractorId, operationId) -> DeletionResult
  DeleteAsync(artifactId, operationId, mode) -> DeletionResult
      Same operation_id is idempotent; different operation_id is a new historical operation.
  ListTombstonesAsync(artifactId) -> IReadOnlyList<ArtifactTombstone>
  SearchAsync(ArtifactQuery) -> IReadOnlyList<ArtifactHit>

IArtifactLocator
  Stage -> simulated | real
  ProbeAsync(artifactRef) -> LocatorProbeResult
      Phase 4 implementation is SimulatedArtifactLocator only.

IDocumentExtractor
  ExtractAsync(stream, hints) -> ExtractedDocument | NotPermitted | Unsupported
      Phase 4 provides the port and test doubles only.

IContextAssembler
  AssembleAsync(ContextRequest, ContextBudget) -> AssembledContext + ContextManifest
      Never exceeds provider context or section budgets; deterministic truncation.

ITokenEstimator
  Estimate(text) -> int      conservative; never exact-count dependent.

IApprovalStore
  CreateAsync(ApprovalDraft) -> ApprovalRequest
  DecideAsync(approvalId, decision, nonce) -> ApprovalRequest
  ConsumeAsync(approvalId, revalidation) -> ApprovalRequest
  ExpireAsync(now) -> int
  ListPendingAsync() -> IReadOnlyList<ApprovalRequest>

IScopeGrantStore
  CreateAsync(GrantDraft, ownerDecision) -> ScopeGrant
      Model path cannot call this.
  RevokeAsync(grantId, reason) -> ScopeGrant
  EvaluateAsync(scopeRequest) -> GrantDecision

IEventSource
  Kind; SubscribeAsync(subscription); ReadAsync(cancellation) -> IAsyncEnumerable<EventEnvelope>
      Phase 4: internal timer and test doubles only.

INotificationSink
  DeliverAsync(Notification) -> DeliveryResult
      Phase 4: inbox only; no OS toast/email/push.

IClock / IIdGenerator
  Injected for deterministic tests; no ambient static time or GUID use in domain logic.
```

---

## Appendix C. IPC v2 frame and error summary

- Transport: existing named pipe, current-user ACL, framed messages.
- Frame maximum: 65,536 bytes. Request text maximum: 16,384 UTF-8 bytes.
- Result payload maximum: 32,768 UTF-8 bytes for v1 operations; v2 list operations paginate
  (default 50, maximum 200) and truncate with a continuation token rather than exceeding the frame.
- Client deadline: 10 seconds for v1 operations; v2 long operations return immediately with an
  operation ID or use bounded pagination.
- Every request has `protocolVersion`; unknown newer versions are rejected with
  `unsupported_protocol`.
- Standard errors: `invalid_request`, `unknown_operation`, `unsupported_protocol`, `not_found`,
  `conflict`, `operation_id_conflict`, `migration_required`, `feature_disabled`,
  `approval_required`, `approval_expired`, `scope_denied`, `rate_limited`.
- Errors never include paths, content, prompts, model output or secrets.

---

## Appendix D. Configuration keys (all optional, safe defaults)

```text
Migration:AutoApply=false
Memory:Enabled=false
Experience:Enabled=false
Artifacts:Enabled=false
Approvals:Enabled=false
Proactive:Enabled=false
Embeddings:Enabled=false

Backup:Directory=%LOCALAPPDATA%\RIO\backups
Backup:RetainUntilOwnerAccepts=true

Retrieval:Weights:Lexical=1.0
Retrieval:Weights:Entity=0.8
Retrieval:Weights:Temporal=0.6
Retrieval:Weights:Experience=0.8
Retrieval:Weights:Artifact=0.8
Retrieval:Weights:Graph=0.3
Retrieval:Weights:Semantic=0.5

Context:MaxTotalTokens=<provider context - 128>
Context:ReserveForOutputRatio=0.25
Context:ReserveForSystemRatio=0.10

Approvals:InteractiveExpiryMinutes=15
Approvals:R1GrantExpiryHours=24

Proactive:MaxEventsPerTick=20
Proactive:MaxNotificationsPerDay=100
Proactive:CooldownMinutes=60
Proactive:DedupWindowHours=24

Retention:MemoryShortDays=30
Retention:MemoryStandardDays=365
Retention:MemoryLongYears=5
Retention:FollowUpDaysAfterClose=365
Retention:TombstoneDays=365
```

No key contains a secret. Loading an unknown key is not an error for forward compatibility, but an
unknown key MUST NOT silently change security behavior.

---

## Appendix E. Milestone-to-requirement traceability

| Milestone | Primary requirements | Primary sections |
|---|---|---|
| M0 | Migration, backup, schema v2, protocol negotiation | §3.1, §11, §15.1, Appendix A |
| M1 | Memory, experience, artifacts, deletion | §5–§9, §15.2 |
| M2 | Retrieval, context, evaluation | §10, §17.3 |
| M3 | Continuity, recovery, resume | §12 |
| M4 | Approval, scopes, descriptor v2 | §13 |
| M5 | Proactive events, follow-ups | §14 |
| M6 | Integration, security, performance, docs | §17–§19 |

---

## Appendix F. Definition of done for the phase

Phase 4 is complete only when:

1. M0–M6 are each accepted against their exit criteria.
2. Every §17.4 acceptance criterion passes or has an explicit owner-approved exception.
3. No locked decision is contradicted and no deferred capability is implemented.
4. Documentation, runbook and limitation report are current.
5. The owner has completed the manual checks in §17.5.
6. All work is committed through the normal reviewed process; this specification does not authorize
   implementation by itself.
