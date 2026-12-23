# Phase 4 — M1b Stage 4 Design Specification

Status: **design finalized with owner-approved decisions; awaiting implementation authorization**.
This document is a contract and implementation-readiness audit only. No IPC operation, protocol
constant, DTO, store method, schema change, test, or runtime behavior has been implemented by this
task.

Date: 2026-12-20

Authoritative sources consulted: `AGENTS.md`, `docs/IMPLEMENTATION_PROTOCOL.md` (implementation
protocol), `docs/architecture/PHASE_4_SPECIFICATION.md` (especially §5–§9, §7.5, §14.6, §15,
§16.2, §17–§18, Appendices A–D), `docs/DECISIONS.md` (D-020, D-021, D-022),
`docs/DEVELOPMENT_STATUS.md`, `docs/architecture/PHASE_1_SPECIFICATION.md`, the IPC v1/v2 contracts
and transport (`src/Rio.Contracts`, `src/Rio.Transport.NamedPipes`), the memory IPC implementation
and tests, and
the Stage 1–3 experience domain, store, runtime and tests.

---

## 1. Scope and exclusions

### 1.1 Objective

Define the smallest additive IPC v2 contract and matching application/store semantics needed for
the M1b user controls over existing experience history:

- `experience-list` — bounded, filtered, paginated history for the configured scope.
- `experience-get` — one in-scope non-deleted experience retrieved through an exact single-section
  selector (`overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`,
  `artifacts`), with bounded child pagination.
- `experience-delete` — existing idempotent experience deletion with tombstone/audit and deletion
  propagation.
- `followup-list` — bounded, filtered, paginated obligations for the configured scope.
- `followup-update` — explicit user edit and state transition for an in-scope follow-up.
- `experience-correct` — owner-approved additive IPC v2 operation for §7.5 summary correction
  inside immutable schema v2 (D-022), without rewriting the original objective or verification
  metadata.

The design must remain inside immutable schema v2, existing IPC negotiation and frame rules, and
the already-accepted Stage 1–3 behavior.

### 1.2 In scope for this design

- Exact audit of what exists versus what is missing for each operation.
- Strict additive v2 DTOs with exact fields and bounds.
- Scope/authorization behavior, including the configured `Experience:ScopeId`.
- Pagination, deterministic ordering, byte-bounded responses and continuation tokens.
- Summary correction without rewriting the original objective, with optimistic concurrency,
  idempotency, and content-free audit.
- Follow-up update fields, allowed transitions, forbidden immutability, concurrency, idempotency
  and deletion behavior.
- Sanitized error mapping and protocol/feature visibility.
- Complete test matrix identifying reusable existing tests and new tests.
- Acceptance criteria and remaining implementation risks.

### 1.3 Explicit exclusions

- No source-code implementation, protocol behavior change, schema v2 alteration, migration, new
  package, database access, or Windows/system change.
- No changes to M1b Stages 1–3 implementation or accepted behavior.
- No artifact registry, retrieval/context assembly, approvals, scope grants, proactive scheduler,
  resume flow, proactive follow-up creation, or M2–M6 work.
- No experience creation IPC (`experience-create`) and no follow-up creation IPC: experience
  creation remains application-owned through `IExperienceStore.RecordAsync`.
- No deletion or rewriting of original objectives through any user control.
- No restoration of deleted experiences (deleted task identities remain non-reusable).
- No external side effects, and no implementation before separate Stage 4 implementation
  authorization (the operation list including `experience-correct` is approved by D-022).

---

## 2. Existing implementation audit

### 2.1 What exists and is reusable

| Area | Existing capability | Stage 4 usability |
|---|---|---|
| IPC envelope/protocol | `Protocol` v2 with v1 fallback, frame max 65,536 bytes, result envelope max 32,768 bytes, strict `ContractJson` (`UnmappedMemberHandling.Disallow`, depth 16), exact-field dispatch for memory; transport rejects unsupported versions with `unsupported_protocol` and oversized/invalid frames. | Reuse unchanged. Add operation names, DTOs and advertisement only in the future implementation stage. |
| Memory IPC precedent | `MemoryContracts.cs` and `MemoryIpcTests.cs`: snake_case wire strings, string timestamps, strict exact-field `TryPayloadExact`, feature-disabled behavior, v1 `unknown_operation`, sanitized errors, pagination default 50/max 200, optimistic concurrency using `content_hash`, operation-ID deletion idempotency through `AuditEvents.event_key`. | Reuse patterns; do not change memory behavior. |
| Experience domain | `TaskExperience`, `ExperienceDraft`, `ExperienceDecision`, `FollowUp`, `FollowUpDraft`, `ExperienceHit`, `ExperiencePage`, `ExperienceQuery`, `ExperienceDeletionResult`; all §7.1/§14.6 scalar and relationship fields. | List/get/delete can project existing records. No update/correction type or follow-up list/update types exist yet. |
| Policy | Bounds and validation for drafts, decisions, follow-ups, queries, IDs, hashes, reason codes, operation IDs, continuation tokens, strict UTF-8, credential-like screening, wire-name conversion. Limit default 50/max 200, continuation token max 512 chars. | Reuse. Missing: edit/correction validation, transition validation, computed follow-up version token, configured-scope binding. |
| Store | `IExperienceStore` / `SqliteExperienceStore`: `RecordAsync`, `FindByTaskAsync`, `GetAsync`, `FindSimilarAsync`, `AddDecisionAsync`, `AddFollowUpAsync`, `SearchAsync`, `DeleteAsync`. | `GetAsync`, `SearchAsync`, `DeleteAsync` support list/get/delete. Missing follow-up list/update and summary correction methods. |
| Store search behavior | Scope-bound offset continuation token bound to scope + filter fingerprint; filters before pagination; `ORDER BY created_utc DESC, experience_id DESC`; excludes `status='deleted'`; `limit + 1` look-ahead. | Reuse ordering/token pattern. Current `SearchAsync` has count-only page sizing and no response-byte budget. |
| Store get behavior | `GetAsync` filters `scope_id=$scope AND status<>'deleted'`, loads all decisions/follow-ups/entity links/artifact links with same-scope joins and deterministic child ordering. | Reuse scope/deleted filtering and child order. Current API has no bounded child/response sizing. |
| Store delete behavior | Transactional deletion: removes `ExperienceDecisions`, experience-owned `FollowUps`, `ExperienceEntities`, `ExperienceArtifacts` links; removes experience embeddings/FTS; scrubs `TaskExperiences` row to `status='deleted'` while retaining unique `task_id`; marks same-scope `task_outcome` memory `source_state='source_deleted'`; retains artifacts/memory rows; writes content-free `experience.deleted` audit keyed `experience.delete:<operationId>`; same-operation replay returns prior result; reused parameters write content-free `experience.delete_conflict:<operationId>:<fingerprint>` and throw `ExperienceOperationIdConflictException`. | Already satisfies the Stage 4 `experience-delete` contract; only IPC exposure and error mapping are missing. |
| Experience runtime (Stage 3) | `ExperienceRuntimeCoordinator` creates one idempotent experience per terminal task; partial `agent_execution` reports create open experience-owned follow-ups with `SourceKind=Experience`, `SourceRef=<stepId>`, configured scope, `Priority="unspecified"` sentinel, null due/decider; runtime is gated by `Experience:Enabled` and configured `Experience:ScopeId`. | Existing data is compatible with the approved read/update DTOs. Preserve the `"unspecified"` priority value; do not invent priority vocabulary. |
| Schema v2 | `TaskExperiences` (`experience_id` PK, unique `task_id`, scope, objective/objective_hash, timestamps, outcome, summaries, importance, sensitivity, retention_class, status, source_trust, policy_version, last_verified_utc, content_hash, derived_stale); child tables with cascade; `FollowUps` (`follow_up_id` PK, nullable `experience_id` FK cascade, source_kind/ref, scope, text, due_utc, priority, state, created/updated, decided_by); `AuditEvents` with unique partial index on `event_key`. No version/status history table and no follow-up version column. | No migration is required for the approved design. Correction uses existing `content_hash`; follow-up concurrency uses a computed version token; idempotency uses `AuditEvents.event_key`. |
| Authorization source | Current-user named-pipe transport; runtime feature options `Experience:Enabled=false` by default and validated `Experience:ScopeId`. Existing memory IPC validates requested scope through the store, not a grant. | Experience IPC should additionally bind requests to configured `Experience:ScopeId` and gate on `Experience:Enabled`; no client authorization/role overrides exist or will be accepted. |

### 2.2 Exact gaps

1. **Protocol/contracts:** no `experience-list`, `experience-get`, `experience-delete`,
   `followup-list`, `followup-update`, or approved `experience-correct` constants, operation
   classification, health advertisement, or DTOs.
2. **Runtime dispatch:** `RuntimeRequestHandler` has no experience/followup branch, no v1/v2 handling
   for them, no feature/scope check, no exact-field validation, no exception-to-sanitized-error
   mapping, and does not advertise experience operations in `health`.
3. **Store domain methods:** no list-follow-ups method; no follow-up get/update method; no
   experience summary correction method; no computed follow-up version token; no byte-bounded
   response pagination support; no correction or follow-up idempotency/conflict audit helpers.
   `GetAsync` loads
   unbounded child row sets and `SearchAsync` paginates only by count.
4. **Policy:** no summary-correction validation, no immutable-field enforcement (enforced by request
   shape), no follow-up transition matrix validation, no follow-up field edit validation separate
   from creation, no credential screening semantics for update paths, no configured-scope check.
5. **Exceptions:** no typed conflict exception for stale correction/follow-up versions or invalid
   follow-up transitions, and no distinct credential-like exception from the experience store.
6. **Tests:** no experience/follow-up IPC tests, no correction or follow-up transition tests, no
   concurrent update/replay tests, no response-byte ceiling tests, no configured-scope tests for
   experience IPC. Existing stage 1–3 tests remain reusable.
7. **Documentation:** implementation report/runbook for Stage 4 do not exist and must not be created
   until implementation is separately approved.

### 2.3 Schema/migration finding

All approved operations are representable on immutable schema v2:

- Correction updates the single `TaskExperiences` row's bounded summary columns and recomputes
  `content_hash`; the unique `task_id`, `experience_id`, `objective`, and `objective_hash` remain
  untouched.
- Correction/follow-up idempotency and conflict evidence use `AuditEvents.event_key`.
- Follow-up optimistic concurrency is computed from the current row fields and compared inside the
  transaction, requiring no stored version column.
- No new table, column, index, or migration is needed. **A future requirement for retrievable
  historical summary versions or per-version text would require schema migration and is out of
  scope; it must stop for owner/architecture approval rather than assume migration.**

---

## 3. Operation-by-operation contracts

All operations below are additive IPC **v2** operations. Requests are strict objects with exact
fields; missing required fields, duplicate keys, unknown fields, malformed JSON, invalid enum
spellings, invalid UTF-8, invalid tokens, or invalid IDs return `invalid_request` with a sanitized
message and no content echo. Results use `ContractJson` camelCase and snake_case wire enums.

Common rules:

- Required `scopeId` is never optional and never a wildcard. In Stage 4 runtime it must equal the
  configured `Experience:ScopeId`; otherwise return `scope_denied` before store access. When the
  request scope matches configured, unknown store scopes and cross-scope IDs map to `not_found`
  (no existence leak).
- Every mutation requires a stable `operationId` (existing token pattern
  `^[A-Za-z0-9._:-]{1,128}$`) and `reasonCode` (existing `^[a-z][a-z0-9_.-]{0,63}$`).
- Every request has no client-supplied actor, role, permission, risk, trust, approval, owner, scope
  override, created/updated timestamp, or audit field. Unknown such fields are rejected by exact
  field validation.
- Every result excludes raw prompts, model output, tool payloads, credentials/secrets, filesystem
  paths, internal stack traces and exception text. Existing bounded experience fields are returned
  only by the appropriate get/list projection.
- All timestamps on the wire are ISO-8601 round-trip UTC strings formatted with
  `ExperiencePolicy.Format` (`"O"` invariant); requests accept `DateTimeOffset`-parsable values via
  the existing strict JSON options.
- `Experience:Enabled=false` default: no experience/followup operation is advertised or accepted;
  calls return `feature_disabled`. v1 callers always see only the four v1 operations and calling an
  experience operation with `protocolVersion=1` returns `unknown_operation`.

### 3.1 `experience-list`

**Purpose:** deterministic, filtered, scope-bound, paginated history projection.

**Request:** `ExperienceListRequest`
`scopeId` (required), optional `outcome`, `entityId`, `createdFromUtc`, `createdToUtc`, `limit`,
`continuationToken`. Filters map exactly to existing `ExperienceQuery` and apply before pagination:
`outcome` is a §7.1 outcome wire value; `entityId` matches same-scope `ExperienceEntities` joins;
`createdFromUtc <= createdUtc <= createdToUtc`; invalid range or out-of-bounds limit/token is
`invalid_request`.

**Ordering and pagination:** `created_utc DESC, experience_id DESC`. Default limit 50, maximum 200
(`limit` absent or null -> 50; values < 1 or > 200 rejected). Continuation tokens are store-issued,
opaque, max 512 ASCII characters, bound to scope and normalized filter fingerprint, and invalid or
mismatched tokens are rejected without revealing scope/filter data. Existing `SqliteExperienceStore`
offset token semantics may be reused, but the token offset must reflect the exact number of items
actually returned (see byte budget below).

**Byte budget:** the serialized response envelope must remain within the existing
`Protocol.MaxResultBytes` ceiling (32,768 UTF-8 bytes, currently enforced for all responses by
`PipeProtocol`). The page is filled in deterministic order until either `limit` items are included
or adding the next item would exceed the ceiling; the response then ends early and returns the
continuation token for the next unfetched offset. If not even the next single item can fit within
the ceiling, return sanitized `result_too_large` (no truncation, no generic oversized
`internal_error`). `PipeProtocol` must never return its generic oversized `internal_error` for an
allowed experience list request. (This requires future store or runtime byte-budget handling; see
gaps/risks.)

**Result:** `ExperienceListResult(items: ExperienceSummary[], continuationToken: string|null)`.
`items` is empty with null continuation token when no rows match. Deleted experiences are excluded.
`ExperienceSummary` mirrors existing `ExperienceHit` and deliberately omits summaries, decisions,
follow-ups, entity/artifact rows and derived content. No status filter is offered in Stage 4
because §15.2 specifies date/entity/outcome filters and deleted rows are already excluded; archived/
redacted rows remain visible with their status string.

**Read/write/audit:** read-only, no audit event, no writes, no schema change.

### 3.2 `experience-get`

**Purpose:** retrieve one non-deleted in-scope experience through an exact single-section selector
(D-022). One section is returned per request; no operation returns the whole experience or
unbounded child collections.

**Request:** `ExperienceGetRequest` with exact fields:
`scopeId` (required ID), `experienceId` (required ID), `section` (required wire enum string:
`overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`), optional
`limit` (1..200, default 50), and optional `continuationToken` (1..512 `[A-Za-z0-9_-]`). `limit`
and `continuationToken` are allowed only for the child sections `decisions`, `followups`,
`entities`, and `artifacts`; including them for `overview`, `objective`, or `summaries` is rejected
with `invalid_request`. Unknown/missing/duplicate fields, unknown section spelling, bad IDs, bad
limit, or malformed/mismatched tokens return `invalid_request`.

**Common behavior:** request `scopeId` mismatch with configured `Experience:ScopeId` returns
`scope_denied` before store access. Deleted, unknown, or another-scope experience IDs (with a
matching configured request scope) return `not_found` with no content. Read-only, no audit event,
no writes, no schema change. All sections share the response budget defined below.

**Section-specific responses:**

- `overview` → `ExperienceOverviewResult`: bounded identity, outcome, status and timestamp metadata:
  `experienceId`, `taskId`, `sessionId?`, `scopeId`, `outcome`, `status`, `createdUtc`,
  `startedUtc?`, `completedUtc?`, `lastVerifiedUtc?`, `contentHash`, `derivedStale`. No objective,
  summaries, or children.
- `objective` → `ExperienceObjectiveResult`: `experienceId`, `scopeId`, `taskId`, `objective`,
  `objectiveHash`, `contentHash`. Objective is retrieved independently of summaries and children.
- `summaries` → `ExperienceSummariesResult`: `experienceId`, `scopeId`, `executionSummary?`,
  `outcomeSummary?`, `decisionSummary?`, `contentHash`. Summaries are retrieved independently of
  objective and children.
- `decisions` → `ExperienceDecisionsResult`: `experienceId`,
  `items: ExperienceDecisionView[]`, `continuationToken: string|null`. Each item:
  `decisionId`, `experienceId`, `summary`, `rationale?`, `decidedUtc`. Deterministic order
  `decided_utc ASC, decision_id ASC`.
- `followups` → `ExperienceFollowUpsResult`: `experienceId`, `items: FollowUpView[]`,
  `continuationToken: string|null`. Each item uses the exact `FollowUpView` shape of
  `followup-list` (including opaque server-computed `version`). Deterministic order
  `created_utc ASC, follow_up_id ASC`.
- `entities` → `ExperienceEntitiesResult`: `experienceId`,
  `items: ExperienceEntityLinkView[]` (`experienceId`, `entityId`), `continuationToken:
  string|null`. Deterministic order `entity_id ASC`.
- `artifacts` → `ExperienceArtifactsResult`: `experienceId`,
  `items: ExperienceArtifactLinkView[]` (`experienceId`, `artifactId`, `role`), `continuationToken:
  string|null`. Deterministic order `artifact_id ASC, role ASC`. Only link identity/role is
  returned; no artifact metadata beyond link identity/role is invented, and artifact metadata
  survives experience deletion and is not copied.

**Child pagination:** child sections default limit 50, maximum 200. Continuation tokens are
store-issued, opaque, max 512 ASCII characters, and bound to `scopeId`, `experienceId`, and
`section` (invalid or mismatched tokens return `invalid_request` without revealing binding data).
Child pages use deterministic ordering above with unique tie-breakers.

**Exact response-budget rule (all sections):** the serialized response envelope must stay
within the existing `Protocol.MaxResultBytes` ceiling of 32,768 UTF-8 bytes. Page assembly measures
the actual serialized response size, adding items in deterministic order until either `limit` is
reached or the next item would exceed the ceiling. If at least one item fits, the page ends before
the first item that would exceed the budget and returns a continuation token for the next unfetched
offset (the token offset reflects the exact number of items returned). If no item can fit for the
next unfetched row (a single item exceeds the budget), or if a non-child section (`overview`,
`objective`, or `summaries`) would exceed the budget, return sanitized `result_too_large` with no
content echoed. No section silently truncates fields or items, and no allowed request returns the
generic oversized `internal_error`. A normal empty child result returns `items: []` and
`continuationToken: null`.

### 3.3 `experience-delete`

**Purpose:** expose existing idempotent user deletion of one experience.

**Request:** `ExperienceDeleteRequest(scopeId, experienceId, operationId, reasonCode)`; all required,
validated by existing policy helpers.

**Result:** `ExperienceDeleteIpcResult(experienceId, scopeId, taskId, outcome, tombstoneId,
alreadyDeleted)` mirroring `ExperienceDeletionResult` with snake_case `outcome` and
`tombstoneId = "experience.delete:" + operationId`.

**Behavior (reuses `SqliteExperienceStore.DeleteAsync`):**

- One `BEGIN IMMEDIATE` transaction removes experience decisions, experience-owned follow-ups,
  entity links, artifact links, experience-owned embeddings/FTS rows; scrubs the retained
  `TaskExperiences` row (`status='deleted'`, content fields blanked, `objective_hash`/`content_hash`
  blank, timestamps/importance/sensitivity/trust/derived_stale normalized) while preserving unique
  `task_id` identity; marks only same-scope `task_outcome` memory whose `source_ref` is the task or
  experience ID as `source_state='source_deleted'`; leaves artifacts and other memory untouched;
  writes content-free `experience.deleted` audit keyed `experience.delete:<operationId>`; runs FK
  integrity verification.
- Same `operationId` with identical parameters returns the prior result with `alreadyDeleted=true`
  and no duplicate audit/tombstone. Same `operationId` with different experience/scope/reason
  writes an idempotent content-free `experience.delete_conflict:<operationId>:<fingerprint>` audit
  and returns `operation_id_conflict`; audit failure rolls back.
- Unknown/deleted/already-gone target without prior matching operation -> `not_found`; a new
  delete after a prior successful delete returns `not_found` (only operation replay returns the
  prior result).
- `experience-get`/`experience-list` and child follow-up queries exclude the deleted record and
  cascaded follow-ups. Artifacts remain; derived memory remains flagged `source_deleted`.

### 3.4 `followup-list`

**Purpose:** list obligations visible in the configured scope with bounded filtering/pagination.

**Request:** `FollowUpListRequest(scopeId, experienceId?, state?, sourceKind?, limit?,
continuationToken?)`. `scopeId` required; `experienceId` optional exact filter (same scope, must be
valid ID; unknown/deleted/out-of-scope experience filter returns `not_found`, consistent with
`experience-get` and documented in tests); `state` is wire enum
`open|suggested|accepted|dismissed|completed|expired`; `sourceKind` is wire enum
`experience|event|obligation|user`. `limit` default 50/max 200; token max 512, bound to scope and
filter fingerprint.

**Ordering:** `created_utc DESC, follow_up_id DESC` (unique tie-breaker; stable across pages).
Returns all in-scope rows including proactive rows with `experienceId=null` when no experience
filter is supplied; in M1b only experience-owned rows exist. Deleted experiences' owned follow-ups
are already cascade-removed; no deleted rows returned.

**Result:** `FollowUpListResult(items: FollowUpView[], continuationToken: string|null)`, with the
same byte-budgeted page assembly as `experience-list` so the serialized response envelope never
exceeds the 32,768-byte ceiling; if the next single item cannot fit, return sanitized
`result_too_large` rather than truncating. Empty result -> empty items, null token.

**Read/write/audit:** read-only, no audit event.

### 3.5 `followup-update`

**Purpose:** explicit user edit/correction and state transition of one in-scope follow-up.

**Request:** `FollowUpUpdateRequest` with exact fields:
`scopeId`, `followUpId`, `operationId`, `expectedVersion`, `reasonCode`, `text`,
`dueUtc` (nullable but key required; null clears due date), `priority`, and `state`
(required wire enum). All fields are required; unknown fields are rejected. No `decidedBy`,
`experienceId`, `sourceKind`, `sourceRef`, `createdUtc`, `updatedUtc`, `version`, scope override,
actor, or ownership field is accepted, so ownership/scope/source identity and actor identity are
immutable or server-controlled by construction.

**Validation:** reuse `ValidateFollowUpDraft`-equivalent text/priority/reference/UTF-8 bounds and
credential-like screening; `expectedVersion` must be a 64-char lowercase hex SHA-256 token;
`state` must parse strictly as a wire enum. Editable fields are `text`, `dueUtc`, and `priority`
only. Immutable fields are `followUpId`, `experienceId`, `scopeId`, `sourceKind`, `sourceRef`, and
`createdUtc` (plus server-managed `updatedUtc`, `version`, `decidedBy`). Reject no-op updates
(same state and no editable-field change, unless idempotent replay of the same operation) with
`invalid_request`; same-state edits are allowed only for non-terminal states when at least one
editable field changes; stale `expectedVersion` -> `conflict`; disallowed transition -> `conflict`;
unknown/deleted/out-of-scope follow-up -> `not_found`.

**Result:** updated `FollowUpView` including recomputed opaque server-computed `version` and the
server-assigned `decidedBy` marker when applicable. Replay of the same `operationId` with the same
request fingerprint returns the recorded result only if the row still matches the recorded new
version; if state advanced afterward, return `conflict` without overwriting. Reusing `operationId`
with different parameters returns `operation_id_conflict` and writes an idempotent content-free
conflict audit.

**Actor provenance:** `decidedBy` is never client-controlled. On a state transition to `accepted`,
`dismissed`, or `completed`, the runtime assigns the exact schema-compatible marker
`"owner"` (the same owner-originated actor marker used by existing store audit events). On
same-state non-terminal edits, the existing `decidedBy` value is preserved. `expired` is
system-owned and cannot be set or reached through IPC.

**Persistence/transaction:** one `BEGIN IMMEDIATE` transaction loads the row by `follow_up_id` and
scope (joining experience scope/status when `experience_id` is non-null), checks current computed
version against `expectedVersion`, validates transition, applies the update (including
`decided_by="owner"` only for transitions to `accepted`/`dismissed`/`completed`), sets
`updated_utc=now`, writes content-free `followup.updated:<operationId>` audit, and commits
atomically. See §7–§8.

### 3.6 `experience-correct`

**Status:** approved by D-022 as an additive IPC v2 operation resolving §7.5 ("corrections create
a new experience version or update the summary with an audit event; the original objective is not
silently rewritten"). It uses schema-v2-compatible in-place correction with no schema migration
or historical version table.

**Request:** `ExperienceCorrectRequest` with exact fields:
`scopeId`, `experienceId`, `operationId`, `expectedContentHash`, `reasonCode`, `executionSummary`
(nullable but key required), `outcomeSummary` (nullable but key required), `decisionSummary`
(nullable but key required). The three summaries are full replacements (explicit null clears the
summary; omission is rejected), avoiding ambiguous omit-vs-null semantics. No objective, outcome,
task/experience ID, scope, session, timestamps, importance, sensitivity, sourceTrust, policyVersion,
status, children, or audit fields are accepted.

**Validation:** each non-null summary bounded to 4,096 UTF-8 bytes, valid Unicode, credential-like
screened; `expectedContentHash` 64-char lowercase SHA-256; at least one summary differs from the
stored value (otherwise `invalid_request`); experience must be in-scope, non-deleted, and `active`
(otherwise `not_found` for deleted/unknown, or `conflict` for unsupported status); stale
`expectedContentHash` -> `conflict`.

**Semantics:** correction may change **only** `execution_summary`, `outcome_summary`,
`decision_summary`, and the derived `content_hash`. Preserve `objective`, `objective_hash`,
`task_id`, `experience_id`, `scope_id`, `session_id`, all timestamps (`created_utc`,
`started_utc`, `completed_utc`, `last_verified_utc`), `outcome`, `importance`, `sensitivity`,
`retention_class`, `source_trust`, `policy_version`, `status`, `derived_stale`, and all child rows.
A user correction is **not** independent verification of task execution: do **not** set
`last_verified_utc` to the correction time and do **not** clear `derived_stale`. Recompute
`content_hash` with the existing `experience-content-v1` length-prefixed algorithm over
`(objective, outcome, new summaries)`. This creates a content-hash chain in audit while preserving
the original objective and verification metadata exactly. It does not create a second row or
retrievable prior summary text; see risks.

**Result:** `ExperienceCorrectResult(experienceId, taskId, scopeId, contentHash, changedFields)`
where `changedFields` is a sorted array of `executionSummary`, `outcomeSummary`,
`decisionSummary` names that changed.

**Idempotency/audit:** one transaction updates the row and writes content-free
`experience.corrected` audit keyed `experience.corrected:<operationId>` containing
`experienceId`, `taskId`, `scopeId`, `oldContentHash`, `newContentHash`, `changedFields`,
`reasonCode`, `timestamp` (and a request fingerprint); no summary text or objective. Same
operation replay with matching parameters returns the result if current `contentHash` equals the
recorded new hash, otherwise `conflict`; different parameters reuse writes idempotent content-free
`experience.correct_conflict:<operationId>:<fingerprint>` audit and returns `operation_id_conflict`.
Audit insert failure rolls back the update.

---

## 4. DTO fields and bounds

Wire names are camelCase properties; enum-like values are explicit snake_case strings independent
of CLR enum names/numeric values. Nullable keys marked `?` may be omitted only where the contract
says optional; "required nullable" keys must be present and may be JSON `null`.

### 4.1 Requests

| DTO | Fields and bounds |
|---|---|
| `ExperienceListRequest` | `scopeId` required ID (<=128 chars, no control chars); `outcome?` wire enum; `entityId?` ID; `createdFromUtc?`, `createdToUtc?` timestamps (from <= to); `limit?` 1..200 (default 50); `continuationToken?` 1..512 `[A-Za-z0-9_-]`. |
| `ExperienceGetRequest` | `scopeId`, `experienceId` both required valid IDs; `section` required wire enum `overview`|`objective`|`summaries`|`decisions`|`followups`|`entities`|`artifacts`; `limit?` 1..200 (default 50) and `continuationToken?` 1..512 `[A-Za-z0-9_-]` allowed only for `decisions`/`followups`/`entities`/`artifacts`. |
| `ExperienceDeleteRequest` | `scopeId`, `experienceId` IDs; `operationId` token `[A-Za-z0-9._:-]{1,128}`; `reasonCode` `[a-z][a-z0-9_.-]{0,63}`. |
| `FollowUpListRequest` | `scopeId` required; `experienceId?` ID; `state?` wire enum (`open`,`suggested`,`accepted`,`dismissed`,`completed`,`expired`); `sourceKind?` wire enum (`experience`,`event`,`obligation`,`user`); `limit?` 1..200 (default 50); `continuationToken?` as above. |
| `FollowUpUpdateRequest` | `scopeId`, `followUpId` IDs; `operationId`, `reasonCode`; `expectedVersion` 64 hex; `text` required nonblank <=4,096 UTF-8 bytes; `dueUtc` required key, nullable timestamp; `priority` required nonblank <=64 UTF-8 bytes; `state` required wire enum. No `decidedBy` field is accepted. |
| `ExperienceCorrectRequest` | `scopeId`, `experienceId` IDs; `operationId`, `reasonCode`; `expectedContentHash` 64 hex; `executionSummary`, `outcomeSummary`, `decisionSummary` required keys each nullable or nonblank <=4,096 UTF-8 bytes. |

### 4.2 Views/results

| DTO | Fields |
|---|---|
| `ExperienceSummary` | `experienceId`, `taskId`, `sessionId?`, `scopeId`, `objective`, `objectiveHash`, `outcome`, `status`, `createdUtc`, `completedUtc?`, `importance`, `sensitivity`, `contentHash`. No summaries/children. |
| `ExperienceListResult` | `items: ExperienceSummary[]`, `continuationToken: string|null`. |
| `ExperienceDecisionView` | `decisionId`, `experienceId`, `summary`, `rationale?`, `decidedUtc`. |
| `ExperienceEntityLinkView` | `experienceId`, `entityId`. |
| `ExperienceArtifactLinkView` | `experienceId`, `artifactId`, `role` (`produced`|`referenced`|`modified`). |
| `ExperienceOverviewResult` | `experienceId`, `taskId`, `sessionId?`, `scopeId`, `outcome`, `status`, `createdUtc`, `startedUtc?`, `completedUtc?`, `lastVerifiedUtc?`, `contentHash`, `derivedStale`. |
| `ExperienceObjectiveResult` | `experienceId`, `scopeId`, `taskId`, `objective`, `objectiveHash`, `contentHash`. |
| `ExperienceSummariesResult` | `experienceId`, `scopeId`, `executionSummary?`, `outcomeSummary?`, `decisionSummary?`, `contentHash`. |
| `ExperienceDecisionsResult` | `experienceId`, `items: ExperienceDecisionView[]`, `continuationToken: string|null`. |
| `ExperienceFollowUpsResult` | `experienceId`, `items: FollowUpView[]`, `continuationToken: string|null`. |
| `ExperienceEntitiesResult` | `experienceId`, `items: ExperienceEntityLinkView[]`, `continuationToken: string|null`. |
| `ExperienceArtifactsResult` | `experienceId`, `items: ExperienceArtifactLinkView[]`, `continuationToken: string|null`. |
| `ExperienceDeleteIpcResult` | `experienceId`, `scopeId`, `taskId`, `outcome`, `tombstoneId`, `alreadyDeleted`. |
| `FollowUpView` | `followUpId`, `experienceId?`, `sourceKind`, `sourceRef?`, `scopeId`, `text`, `dueUtc?`, `priority`, `state`, `createdUtc`, `updatedUtc`, `decidedBy?` (server-assigned `"owner"` on accepted/dismissed/completed transitions), `version` (opaque server-computed 64 lowercase hex SHA-256). |
| `FollowUpListResult` | `items: FollowUpView[]`, `continuationToken: string|null`. |
| `ExperienceCorrectResult` | `experienceId`, `taskId`, `scopeId`, `contentHash`, `changedFields: string[]`. |

### 4.3 Computed follow-up version token

Schema v2 has no follow-up version column. Use the existing length-prefixed/content-hash pattern
to compute an opaque server-computed SHA-256 token (`followup-version-v1`) over the canonical
fields in fixed deterministic order: `followUpId`, `experienceId` (or `-`), `sourceKind` wire,
`sourceRef` (or `-`), `scopeId`, `text`, `dueUtc` formatted or `-`, `priority`, `state` wire,
`createdUtc` formatted, `updatedUtc` formatted, `decidedBy` (or `-`), where each part is
length-prefixed and SHA-256 is lowercase hex. The store recomputes it from the loaded row inside
the update transaction; list/get expose it as `version`. Clients MUST treat `version` as opaque
and MUST NOT interpret its internal structure. This is a value token, not client-supplied
authorization, and requires no schema change.

### 4.4 Error mapping and sanitization

| Condition | Error code (message sanitized, no content/paths/IDs echoed beyond safe generic text) |
|---|---|
| Unsupported protocol version | `unsupported_protocol` (existing envelope validation) |
| v1 caller uses experience/followup op | `unknown_operation` |
| Experience feature disabled | `feature_disabled` |
| Unknown field, missing required field, duplicate key, bad JSON, bad enum/ID/hash/token, section/limit/token misuse, no-op, invalid filter range | `invalid_request` |
| Credential-like content in summaries/text/priority | `credential_like_input` (never echo the input) |
| Request scope differs from configured scope | `scope_denied` (approved additive code; standard Appendix C error) |
| Unknown/out-of-scope/deleted target | `not_found` |
| Stale version/content hash, disallowed follow-up transition, unsupported status, later-state replay | `conflict` |
| Reused operation ID with different parameters | `operation_id_conflict` |
| Serialized response/single item cannot fit within the response budget | `result_too_large` (sanitized; no truncation, no content echo) |
| Unexpected storage/exception | `storage_error` (log exception type only; no content/secret) |

Existing protocol behavior and v1 error shape remain unchanged. Runtime must not expose
`ExperienceValidationException` message text if it could contain input; use fixed messages per
condition.

---

## 5. Authorization and scope model

1. **No client authority:** no request accepts role, actor, approval, risk, trust, owner, grant, or
   capability fields; adding any is rejected as unknown. Experience and follow-up content is data,
   never an authorization instruction. The model never calls this IPC surface.
2. **Feature gate:** experience/followup IPC operations are available only on v2 and only when
   `Experience:Enabled=true` (safe default false). `Experience:Enabled` requires a validated
   `Experience:ScopeId` at startup. Health advertises the operations for v2 only when enabled;
   v1 health and all v1 behavior stay unchanged.
3. **Configured scope binding:** the runtime's experience domain is single-scope in Stage 3
   (`Experience:ScopeId`, `MemoryScopeKind.User` ensured on initialization). IPC requests still
   require an explicit valid `scopeId` but must match the configured value exactly; otherwise
   `scope_denied` before any store call. The store independently enforces existing-scope and
   same-scope joins/filters, so a future multi-scope caller cannot read or mutate cross-scope rows.
   No wildcard, global query, or implicit default scope exists.
4. **Local transport boundary:** current-user named-pipe ACL remains the transport boundary; same-user
   malware is explicitly out of scope (spec §18.1). No elevation, remote access, or new permission
   is introduced.
5. **Deletion authorization:** owner-initiated local IPC delete reuses existing store semantics;
   no physical file deletion occurs and artifacts/memory are not deleted.
6. **Follow-up ownership:** ownership (`experienceId`), scope (`scopeId`), and source identity
   (`sourceKind`, `sourceRef`) are immutable; request DTOs cannot change them. State transitions
   and edits are validated by application code outside the model/client.

---

## 6. Persistence and transaction behavior

1. **Reads (`experience-list`, `experience-get`, `followup-list`):** use existing read transaction
   pattern; no writes, no audit, no cache mutation. Filters execute before pagination; deleted rows
   are excluded via `status<>'deleted'` and same-scope joins. Child queries order deterministically
   with unique tie-breakers.
2. **`experience-delete`:** reuse the existing `SqliteExperienceStore.DeleteAsync` transaction
   unchanged (see §2.1/§3.3). Idempotency/tombstone check precedes target mutation; conflict audit
   and deletion audit are in the same transaction; FK integrity check runs; rollback preserves all
   rows on failure.
3. **`followup-update`:** use `BEGIN IMMEDIATE` (existing non-deferred pattern) to serialize
   concurrent writers. Inside the transaction: validate scope/experience relationship, load row,
   compute and compare `expectedVersion`, validate allowed transition and field edits, update
   `text`, `due_utc`, `priority`, `state`, `decided_by` (`"owner"` only on transitions to
   accepted/dismissed/completed; preserved on same-state edits), `updated_utc=now`; insert
   idempotent content-free audit; commit; return the reloaded view/version. All failures roll back.
4. **`experience-correct`:** `BEGIN IMMEDIATE`; load non-deleted active in-scope row; compare
   `expectedContentHash` with stored `content_hash`; validate summaries/credential
   screening/at-least-one-change; update only the three summary columns and recomputed
   `content_hash`, preserving `last_verified_utc` and `derived_stale`; insert content-free audit;
   commit and return concise result. No child rows, objective, objective_hash, identity, outcome,
   timestamps, verification metadata, provenance, retention or sensitivity field changes. No
   schema migration.
5. **No cross-aggregate side effects:** correction/follow-up update leave artifacts, memory,
   task rows, and other experiences untouched. `lastVerifiedUtc` and `derivedStale` are unchanged
   by user correction (a correction is not verification); no retrieval/cache layer exists in M1b
   to invalidate.
6. **Validation ordering:** strict DTO/field validation and configured-scope/auth checks happen
   before store calls; store policy validation remains defense-in-depth. Credential screening must
   occur before persistence and must not echo content.
7. **Pagination/byte budget:** extension of store or runtime page assembly must be deterministic and
   side-effect free; continuation offset must match items actually returned. No schema/index change
   is anticipated.

---

## 7. Correction and follow-up state semantics

### 7.1 Experience correction (§7.5 resolution inside schema v2)

- **Chosen §7.5 branch:** "update the summary with an audit event", not "create a new experience
  version row" — v2 has unique `task_id`, one experience row per task, no version column and no
  history table. One row per task and identity semantics remain intact.
- **Immutable fields:** objective, objectiveHash, taskId, experienceId, scopeId, sessionId,
  created/started/completed timestamps, outcome, importance, sensitivity, retentionClass, status,
  sourceTrust, policyVersion, lastVerifiedUtc, derivedStale and all child rows. The original
  objective is never rewritten, directly or indirectly through hash side effects;
  `objective_hash` remains unchanged because objective text is unchanged. `lastVerifiedUtc` and
  `derivedStale` are preserved exactly: a user correction is not independent verification.
- **Mutable fields:** `executionSummary`, `outcomeSummary`, `decisionSummary` only, as full
  replacement values with explicit null to clear, plus the derived `contentHash` recomputed over
  unchanged objective/outcome and the new summaries.
- **Provenance:** corrections are user-originated through local IPC; the audit event type
  `experience.corrected` records operation identity, IDs, old/new content hashes, changed field
  names, reason code, and timestamp; `sourceTrust` remains original to avoid rewriting historical
  provenance. The correction does not set or alter `lastVerifiedUtc` and does not clear
  `derivedStale`.
- **Optimistic concurrency:** `expectedContentHash` must equal current `content_hash`; a stale
  value returns `conflict` and no audit/update. New `content_hash` uses existing
  `experience-content-v1` over unchanged objective/outcome and new summaries. Two concurrent
  corrections with the same expected hash: exactly one succeeds; the other sees conflict.
- **No-op and status rules:** correction that changes no summary is `invalid_request`; correction
  of deleted/unknown/out-of-scope is `not_found`; non-active status (`archived`/`redacted`) is
  `conflict` (no Stage 4 operation moves records to those states, so this is defensive).
- **History limitation:** prior summary text is not stored in a retrievable version; audit keeps
  only hash/field metadata because audit must be content-free (§9.3). If the owner requires
  retrievable historical versions or text diff, that is a product/schema change and must stop.

### 7.2 Follow-up state model and allowed transitions

Existing v2 states: `open`, `suggested`, `accepted`, `dismissed`, `completed`, `expired`.

Client (`followup-update`) transition matrix (same-state is allowed only for non-terminal states
and only when at least one editable field changes; terminal states are immutable):

| Current state | Allowed next states via IPC | Notes |
|---|---|---|
| `open` | `accepted`, `dismissed`, `completed` | `open` -> `open` allowed for text/due/priority edit. |
| `suggested` | `accepted`, `dismissed` | `suggested` -> `suggested` edit allowed. |
| `accepted` | `completed`, `dismissed` | `accepted` -> `accepted` edit allowed. |
| `dismissed` | none | Terminal; any update -> `conflict`. |
| `completed` | none | Terminal; any update -> `conflict`. |
| `expired` | none | Terminal and system-owned; not settable or reachable via IPC. |

- Any unlisted transition (including backwards transitions, reopening terminal rows, or setting
  `expired` from IPC) returns `conflict`.
- `decidedBy` is never client-controlled and is not accepted in `followup-update`. On a state
  transition to `accepted`, `dismissed`, or `completed`, the runtime assigns the documented
  owner-originated actor marker `"owner"` in the existing schema-compatible `decided_by` field
  (matching the existing `actor = "owner"` store audit marker). On same-state non-terminal edits,
  the existing value is preserved. `expired` is system-owned, not IPC-settable, and not reachable
  through IPC.
- Preserve runtime-created priority sentinel `"unspecified"` and do not introduce a priority enum;
  updates may set a bounded opaque priority string only if explicitly user-supplied.
- Editing `text`, `dueUtc`, `priority` does not change `sourceKind`, `sourceRef`, `experienceId`,
  `scopeId`, `createdUtc` or `followUpId`.
- Experience deletion cascades/deletes owned follow-ups; later list/get/update returns no row
  (`not_found`). Proactive follow-ups (`experienceId=null`) survive and follow the same state
  matrix. Expiry-by-time and completed/dismissed retention cleanup are future M5/retention work, not
  implemented here.

---

## 8. Audit and idempotency rules

1. **Existing audit identity reused:** `AuditEvents.event_key` has a unique partial index. All new
   mutating events use deterministic operation-ID keys so retries do not duplicate logical effects:
   - `experience.deleted` — existing key `experience.delete:<operationId>`.
   - `experience.delete_conflict` — existing key `experience.delete_conflict:<operationId>:<fingerprint>`.
   - `followup.updated` — key `followup.updated:<operationId>`; conflict event
     `followup.update_conflict:<operationId>:<fingerprint>`.
   - `experience.corrected` — key `experience.corrected:<operationId>`; conflict
     `experience.correct_conflict:<operationId>:<fingerprint>`.
   Event type and key prefix must both match; a key collision with another event type is a
   conflict, not an overwrite.
2. **Idempotency matching:** operation ID replay validates stored content-free details (target,
   scope, operation, parameters via fingerprint/hashes/reason code) and returns the prior outcome
   when current state still matches the recorded post-state; if state advanced after the original
   operation, return `conflict` and never overwrite or re-apply. Same operation ID with different
   parameters writes an idempotent content-free conflict audit and returns `operation_id_conflict`.
   Audit insert failure rolls back the mutation (matching existing deletion behavior).
3. **Audit privacy:** allowed fields are entity kind/opaque IDs, scope ID, old/new content hash or
   computed version, changed field names, old/new follow-up state, reason code, operation ID,
   actor-neutral timestamp, and counts (e.g., deleted child counts). Forbidden fields are objective
   text, summaries, follow-up text, due/priority values, artifact names/paths, prompts, model
   output, tool payloads, credentials/secrets, exception messages and raw requests. Existing
   `experience.created`/`deleted` audit remains content-free; no content is newly logged.
4. **Audit verification:** tests must inspect `AuditEvents.details_json` and assert no content
   text/objective/summary/follow-up/secret appears and event keys/idempotency counts are exact.
5. **Logs:** runtime logs operation/error type and opaque IDs only when necessary; never log request
   text/summaries/follow-up content or exception messages that might contain them.

---

## 9. Test matrix

Legend: **[R]** reusable existing test/pattern; **[N]** new test required. Existing suites:
`tests/Rio.Experience.Tests/ExperiencePolicyTests.cs` (33),
`tests/Rio.Persistence.Tests/ExperienceStoreTests.cs` (19),
`tests/Rio.Runtime.IntegrationTests/MemoryIpcTests.cs`,
`tests/Rio.Runtime.IntegrationTests/RuntimeRequestHandlerTests.cs`,
`tests/Rio.Runtime.IntegrationTests/ExperienceRuntimeIntegrationTests.cs` (36).

### 9.1 Protocol, negotiation and gating

| # | Case | Coverage |
|---|---|---|
| T1 | All four v1 operations unchanged; v1 health returns only four ops; v1 experience/followup calls return `unknown_operation` with v1 echoed version. | **[R]** `RuntimeRequestHandlerTests.FourOperations...`, `MemoryIpcTests.V1RequestsKeepV1Behaviour...`; **[N]** experience/followup variants. |
| T2 | v2 health advertises experience/followup ops only when `Experience:Enabled=true`; disabled returns `feature_disabled` and no advertisement. | **[R]** memory health/gating pattern; **[N]** experience operations. |
| T3 | Existing protocol negotiation remains: v1 client works against v2 runtime; unsupported newer versions rejected `unsupported_protocol`; envelopes echo supported request version; deadlines unchanged. | **[R]** existing transport/request tests (`PipeFrameTests`, `NamedPipeServerTests`); **[N]** no v2 operation visible/available pre-milestone/disabled. |
| T4 | `Experience:Enabled` requires valid `Experience:ScopeId`; configured scope mismatch returns `scope_denied` before store access. | **[R]** `ExperienceRuntimeIntegrationTests.DisabledRecording...`; **[N]** IPC scope denial tests. |

### 9.2 Strict validation, envelopes and sanitization

| # | Case | Coverage |
|---|---|---|
| T5 | Every new DTO rejects unknown fields, missing required fields, duplicate keys, wrong types, non-object payload, bad JSON, bad enum casing/unknown enum, invalid IDs/UTF-8, bad operationId/reasonCode/continuationToken, invalid limit/range. | **[R]** `MemoryIpcTests.MemoryPayloadsAreValidatedStrictly`, `ExperiencePolicyTests`; **[N]** per-operation strict DTO tests. |
| T6 | Credential-like content in correction summaries/follow-up text/priority is rejected with `credential_like_input`, no echo in error/log/audit. | **[R]** `RuntimeRequestHandlerTests.CredentialLikeSubmission...`, `ExperiencePolicyTests`; **[N]** IPC update/correction credential tests. |
| T7 | Sanitized errors contain no content, paths, exception text, secrets; oversized/invalid frames rejected by transport; malformed signed/unsigned tokens rejected. | **[R]** `RuntimeRequestHandlerTests.ErrorLogs...`, `PipeFrameTests`; **[N]** experience/followup error-message assertions. |

### 9.3 List, get and pagination

| # | Case | Coverage |
|---|---|---|
| T8 | `experience-list` filters by outcome/entity/date before pagination, excludes deleted rows, returns only requested scope, deterministic `created_utc DESC, experience_id DESC`, identical objectives remain distinct. | **[R]** `ExperienceStoreTests.SearchFiltersBeforePagination...`, `FindSimilar...`, `Runtime...IdenticalObjectives...`; **[N]** IPC projection tests (no summaries/children in list). |
| T9 | `experience-list` default 50/max 200, continuation token bound to scope+filters, tampered/reused token `invalid_request`, empty result returns empty/null token, next page drains exactly once. | **[R]** store pagination test; **[N]** IPC pagination/token tests. |
| T10 | Response byte ceiling: pages with many/large bounded objectives stop before exceeding 32,768-byte response envelope and continue correctly; no generic oversized `internal_error`. | **[N]** integration test with bounded large records; transport-size assertion. |
| T11 | `experience-get` exact single-section selector returns only the requested section DTO for `overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`; child items are deterministic/ordered and same-scope isolated; artifact link returns identity/role only; deleted/unknown/cross-scope returns `not_found`; section-incompatible `limit`/`continuationToken` returns `invalid_request`. | **[R]** `ExperienceStoreTests.RecordPersistsFull...`, `QueriesAndMutations...`; **[N]** IPC section/projection/ordering/isolation tests. |
| T12 | `experience-get` child default 50/max 200, tokens bound to scope+experienceId+section (tampered/reused/mismatched token -> `invalid_request`), byte-budget page assembly measured on actual serialized response, early page + continuation offset exact, no silent truncation; single item or non-child section exceeding 32,768 bytes returns sanitized `result_too_large`, never generic `internal_error`. | **[N]** sectioned get pagination, token-binding and oversized-item/response tests. |

### 9.4 Deletion propagation

| # | Case | Coverage |
|---|---|---|
| T13 | `experience-delete` removes decisions, owned follow-ups, entity links, artifact links, experience embeddings/FTS; preserves artifacts and memory; marks only same-scope derived `task_outcome` memory `source_deleted`; scrubs row and leaves FK check clean. | **[R]** `ExperienceStoreTests.DeletionRemovesOwnedRows...`, `DeletingPartialExperience...`, `DeletionRollsBack...`; **[N]** IPC round-trip asserts same. |
| T14 | Delete idempotency: same operationId/params returns `alreadyDeleted=true` no duplicate audit; different params returns `operation_id_conflict` with idempotent content-free conflict audit; fresh delete after success is `not_found`; audit failure rolls back. | **[R]** `ExperienceStoreTests.DeletionIsIdempotent...`, `DeletionConflictsAreAudited...`, `DeletionConflictAuditFailure...`; **[N]** IPC error mapping/existing-audit checks. |
| T15 | Deleted task identity cannot be recreated; deleted experience invisible to list/get/correction/update; owned follow-ups no longer list/update; proactive follow-ups survive. | **[R]** `ExperienceStoreTests.DeletedTaskIdentity...`, `ExperienceRuntime...DeletedExperienceIsNotRecreated...`; **[N]** follow-up list/update after delete, proactive survival fixture. |

### 9.5 Correction and follow-up updates

| # | Case | Coverage |
|---|---|---|
| T16 | Summary correction changes only the three summaries and recomputed content hash; preserves objective/objectiveHash, identity/scope/session, all timestamps, outcome, importance/sensitivity, retentionClass, status, sourceTrust/policyVersion, children, lastVerifiedUtc and derivedStale; user correction is not verification; returns changedFields; audit has operation identity/hashes/field names/reason code and no content; omitted summary key rejected, explicit null clears. | **[N]** store + IPC tests. |
| T17 | Correction rejects no-op, oversized/invalid-Unicode/credential content, stale expected hash (`conflict`), unknown/deleted/other-scope (`not_found`), non-active (`conflict`), unknown fields (including objective/outcome/IDs). | **[N]** policy/store/IPC tests. |
| T18 | Correction concurrency: two concurrent updates with same expected hash -> one succeeds, other `conflict`; duplicate operation replay returns prior result when current hash matches; same op different params -> `operation_id_conflict`; later correction then replay -> `conflict`; audit failure rolls back. | **[N]** concurrent transaction and audit tests. |
| T19 | `followup-list` scope/experience/state/sourceKind filters, deterministic ordering, default 50/max 200, bound token, empty/deleted behavior, byte ceiling, proactive rows and no cross-scope leakage. | **[R]** Experience store search patterns; **[N]** store/IPC follow-up list tests. |
| T20 | `followup-update` allowed matrix (open→accepted/dismissed/completed, suggested→accepted/dismissed, accepted→completed/dismissed; same-state only for non-terminal states with at least one editable text/dueUtc/priority change); rejects backwards, reopening terminals, same-state no-op, IPC-set `expired`, invalid/unknown state. | **[R]** `ExperiencePolicyTests.FollowUpDraftsAreValidated`; **[N]** transition matrix tests. |
| T21 | Follow-up updates preserve immutable followUpId/experienceId/scopeId/sourceKind/sourceRef/createdUtc and reject attempts to add them or any client `decidedBy`/actor field; text/due/priority bounds, Unicode, credential screening, null due clears; runtime assigns `decidedBy="owner"` only on transitions to accepted/dismissed/completed and preserves existing value on same-state edits; updatedUtc/version recompute; `expired` never IPC-settable. | **[N]** policy/store/IPC tests. |
| T22 | Follow-up optimistic concurrency `expectedVersion` stale -> `conflict`; concurrent updates one wins; operation replay idempotent; same operationId different params -> `operation_id_conflict`; later-state replay -> `conflict`; audit rollback on failure. | **[N]** store concurrency + audit tests. |
| T23 | Deleting experience during follow-up update: transactions serialize; either update commits then delete cascades, or delete commits and update returns `not_found`; no dangling rows or audit content. | **[N]** concurrency integration test. |

### 9.6 Audit privacy and final checks

| # | Case | Coverage |
|---|---|---|
| T24 | Every new/changed audit event has exact unique/idempotent keys, correct details, no objective/summary/text/due/priority/path/secret/exception content, and conflict audits are idempotent. | **[R]** deletion audit tests; **[N]** correction/follow-up audit leak assertions, raw `AuditEvents` queries. |
| T25 | Logs for new paths contain no content/secrets; unexpected store failure returns `storage_error` with generic message; build 0 warnings/errors; full suite green with disposable databases only. | **[R]** runtime log-capture tests; **[N]** new failure-path tests. |

---

## 10. Acceptance criteria

Acceptance of this design document requires only review/approval; the following are the criteria for
the subsequent implementation stage after explicit master-prompt authorization:

1. Only the approved operation list (`experience-list`, `experience-get`, `experience-delete`,
   `followup-list`, `followup-update`, `experience-correct`) is added; no operation exists or is
   advertised while disabled or for v1; all four v1 operations and existing memory behavior
   remain byte/behavior compatible.
2. Strict exact-field v2 DTOs reject unknown/missing/duplicate fields and malformed values;
   `scopeId` is required and bound to configured `Experience:ScopeId`; no client authorization/
   role/risk/trust/approval/owner/actor override is accepted; cross-scope access is impossible.
3. `experience-list`, sectioned `experience-get` and `followup-list` are deterministic, bounded
   (default 50/max 200 where applicable), byte-limited to the existing 32,768-byte response ceiling
   using actual serialized size, exclude deleted records, preserve task/experience identity and
   artifact/memory deletion semantics, return no unbounded content, and return sanitized
   `result_too_large` if a single item/section cannot fit.
4. `experience-delete` reuses accepted deletion/tombstone/propagation semantics, including
   artifact retention, derived-memory `source_deleted` marking, operation-ID idempotency and
   content-free audit.
5. Experience correction resolves §7.5 without rewriting the objective, preserves all other
   fields (including timestamps, verification metadata, provenance and children), changes only
   the three summaries and content hash, uses content-hash optimistic concurrency, rejects
   no-ops/stale/credential content, and records content-free correction/conflict audit; follow-up
   update enforces the approved transition matrix, immutable ownership/scope/source identity,
   computed version concurrency, runtime-assigned `decidedBy="owner"` marker, operation-ID
   idempotency and content-free audit.
6. No schema change or migration is introduced; no new package; no real database/system change;
   tests run against disposable SQLite only; full suite passes with 0 warnings/errors (existing
   2 skips remain the known opt-in tests unless separately addressed); audit/log leak assertions
   pass; `git diff --check` clean.
7. Documentation status accurately states what is implemented; no implementation claim is made by
   this design task; remaining implementation details in §11 do not reopen the owner-approved
   contract.

---

## 11. Risks and remaining implementation details

All architectural questions previously listed here are resolved by the owner-approved decisions
recorded in §1–§10 and D-022. The following are genuine implementation details/known limitations
for the separately authorized implementation stage; they do not reopen the approved contract:

1. **No retrievable prior summary versions inside schema v2.** In-place summary correction plus
   content-free audit is approved; audit stores only old/new content hashes, operation identity,
   changed field names and reason code, so prior summary text is not retrievable. A future
   requirement for retrievable historical versions or text diffs would require an owner-approved
   schema migration and must not be assumed by the implementation.
2. **Byte-budgeted paging requires extending accepted Stage 2 query/assembly behavior.**
   `SqliteExperienceStore.SearchAsync` currently paginates by item count/offset only. Satisfying
   the actual-serialized-size response budget without changing schema v2 requires either extending
   store paging or runtime-driven bounded page assembly, with token offsets matching the exact
   number of items returned; the existing Stage 2 methods/tests must remain compatible. Sanitized
   `result_too_large` must be produced for a single item/section that cannot fit before
   `PipeProtocol` can emit its generic oversized `internal_error`.
3. **Child-section continuation-token encoding.** The approved contract fixes opacity, maximum
   512 ASCII characters and binding to `scopeId` + `experienceId` + `section`; the exact
   store-internal token encoding (for example reusing the Stage 2 length-prefixed/token pattern
   with section binding) is an implementation detail to choose and test without exposing binding
   data or accepting tampered/mismatched tokens.
4. **Audit event type names for new events.** `experience.corrected`, `experience.correct_conflict`,
   `followup.updated` and `followup.update_conflict` follow the existing implementation-defined
   naming convention (`experience.delete_conflict`), with the audit keys and content-free details
   fixed by §8. Exact constant naming may follow existing store conventions during implementation.
5. **Owner manual verification surface.** No UI/CLI surface for these operations is designed here;
   the implementation stage must provide JSON-pipe client examples/runbook steps and owner manual
   checks. Implementation must not claim owner acceptance until those checks are supplied and run.
6. **SQLite contention and rollback coverage.** Existing suites do not include heavy SQLite
   contention stress; the implementation stage must add targeted concurrent
   correction/follow-up-update/delete serialization, replay and audit-rollback tests on disposable
   databases as specified in T18, T22 and T23.
