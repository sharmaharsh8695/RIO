# RIO - Phase 4 M1b Stage 4 Implementation Report

Date: 2026-12-21 (initial Stage 4 implementation); continuation-token authentication correction completed 2026-12-23; M1b closeout synchronization 2026-12-23
Milestone: Phase 4 M1b Stage 4 - additive IPC v2 experience and follow-up controls
Status: Stage 4 implemented and automated-tested, including authenticated continuation-token correction. Independent source review found no blocking defects. Owner manual acceptance is owner-reported evidence: 23/23 `followup-update` assertions passed, including all `followup-update` cases; it was not independently re-executed by the coding agent. Phase 4 M1b is accepted and complete for its approved scope. Supporting evidence: `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`.

## A. Summary

Stage 4 implements the approved additive IPC v2 surface for experience history and follow-up controls against the existing immutable schema v2. No migration, schema change, new package, live-database access, or system-level change was introduced.

Implemented behavior:

- Added the six approved operations and strict DTO contracts: `experience-list`, `experience-get`, `experience-delete`, `followup-list`, `followup-update`, and `experience-correct`. The operations are advertised only for negotiated v2 when `Experience:Enabled=true` and a valid `Experience:ScopeId` is configured. v1 callers keep only the four original operations; calling an experience operation with v1 returns `unknown_operation`. Disabled mode returns `feature_disabled` and advertises nothing new.
- Requests are exact-field validated (including required nullable keys, duplicate/unknown-field rejection, enum spelling, ID/hash/token/range checks, and credential-like screening). Requests must match the configured `Experience:ScopeId`; a mismatch returns `scope_denied` before any store access. Unknown, deleted, or cross-scope targets return `not_found`.
- `experience-list`, sectioned `experience-get`, and `followup-list` use deterministic ordering, bounded child filters, opaque store-issued continuation tokens bound to scope and filter/section context, and actual serialized response-envelope sizing against `Protocol.MaxResultBytes` (32,768 UTF-8 bytes). Page assembly returns an exact continuation offset, never silently truncates, and returns sanitized `result_too_large` when a single item or non-child section cannot fit before transport serialization.
- `experience-get` returns exactly one of `overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, or `artifacts`. Child sections support limit 1..200 (default 50) and bound continuation tokens; `limit`/`continuationToken` are rejected on scalar sections. Artifact output is limited to link identity and role.
- `experience-correct` changes only `executionSummary`, `outcomeSummary`, `decisionSummary`, and the derived `contentHash` over unchanged objective/outcome and new summaries. It requires `expectedContentHash` optimistic concurrency, rejects no-ops/stale hashes/non-active or deleted records/credential-like content, preserves objective, identity, scope, timestamps, `lastVerifiedUtc`, `derivedStale`, provenance, outcome, importance, sensitivity, retention and all children, and writes content-free idempotent audit (`experience.corrected` / `experience.correct_conflict`).
- `followup-update` enforces the approved transition matrix, immutable ownership/scope/source fields, non-terminal same-state editable updates, terminal immutability, and `expired` non-settability. It validates editable text/due/priority bounds and credential screening, recomputes the opaque SHA-256 `followup-version-v1` token, assigns `decidedBy="owner"` only on transitions to accepted/dismissed/completed while preserving existing values on same-state edits, uses optimistic concurrency and operation-ID replay/conflict handling, and writes content-free audit (`followup.updated` / `followup.update_conflict`).
- `experience-delete` exposes the accepted idempotent store deletion with tombstone/audit, child removal, artifact retention, derived-memory `source_deleted` propagation, operation-ID replay/conflict audit, and deleted-identity protection.
- Runtime maps typed experience failures to sanitized protocol errors and logs only request ID and exception type for unexpected failures; no objective, summary, follow-up text, path, secret or exception message is logged or placed in audit details.
- Added Stage 4 policy, store/transaction/concurrency/audit, and runtime IPC/transport test suites using disposable SQLite databases only.
- Continuation-token authentication correction (2026-12-23): independent review found that Stage 4 continuation tokens were Base64URL-encoded but unauthenticated, allowing a client to change the encoded pagination offset while preserving scope/filter/experience/section fields. All store-issued continuation tokens (`experience-list`, including Stage 2 `SearchAsync`'s shared search token; `experience-get` child sections `decisions`, `followups`, `entities`, `artifacts`; and `followup-list`) are now authenticated with HMAC-SHA-256 over the complete canonical payload (token version, family tag, scope/filter or scope/experience/section binding fingerprint, and exact offset). The 32-byte authentication tag is compared in constant time before any decoded offset is trusted; malformed, truncated, non-canonical, tampered, cross-scope, cross-filter, cross-section, cross-family and unsigned legacy tokens return sanitized `invalid_request`. Tokens remain opaque base64url strings of at most 512 characters. The authentication key is a cryptographically random in-memory per-store/runtime-instance key; it is never persisted to SQLite, audit events, logs or error messages, and outstanding cursors are invalid after a runtime restart or key rotation. Stage 2 `SearchAsync` query/result behavior is preserved on the same authenticated token path.

## B. Files changed

Created in Stage 4:

- `src/Rio.Contracts/ExperienceContracts.cs` - Stage 4 request, view, and result DTOs with required nullable-key markers for exact wire shape.
- `src/Rio.Experience/ExperiencePages.cs` - page selector delegate, follow-up query/page records, decision/entity/artifact page records, and correction result.
- `src/Rio.Persistence/ContinuationTokenProtector.cs` - continuation-token authentication correction: per-instance random in-memory HMAC-SHA-256 key, canonical payload version/tag/binding/offset issuance, strict base64url decoding, constant-time tag verification before offset acceptance, 512-character bound, and sanitized validation errors.
- `tests/Rio.Experience.Tests/ExperienceStage4PolicyTests.cs` - transition matrix, version determinism/opacity and null/empty distinction, correction/follow-up bounds, credential and malformed-hash/token validation tests.
- `tests/Rio.Persistence.Tests/ExperienceStage4StoreTests.cs` - bounded store paging/token binding, authenticated-token adversarial regression tests for list/child/follow-up-list families (payload offset-only modification with binding preserved, tag/binding/auth-tag modification, truncation, malformed base64url, cross-binding/section/family reuse, same-instance validity and new-instance key rotation), correction and follow-up transactional/idempotent/content-free audit tests, concurrent one-winner tests, and delete/update serialization tests.
- `tests/Rio.Runtime.IntegrationTests/ExperienceStage4IpcTests.cs` - runtime/IPC/transport tests for all six operations, all seven get sections, v1/v2 gating, strict DTO validation, scope denial, credential rejection, byte-budget pages, authenticated-token tampering/cross-binding/restart `invalid_request` cases, delete propagation, sanitized errors/logs, and named-pipe framing.
- `docs/PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md` - this report.
- `docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md` - disposable-database verification, operation examples, owner manual checks and limitations.

Modified in Stage 4:

- `src/Rio.Contracts/Protocol.cs` - six operation constants, sanitized error-code constants, `ExperienceOperations`, `IsExperienceOperation`, and optional `experienceEnabled` advertisement in `GetSupportedOperations` while preserving two-argument callers.
- `src/Rio.Experience/ExperienceExceptions.cs` - typed conflict, operation-ID conflict, credential-like, and result-too-large exceptions with sanitized messages.
- `src/Rio.Experience/ExperiencePolicy.cs` - correction/follow-up-update validation, transition matrix, `followup-version-v1` canonical hash, lowercase digest checks, credential screening and page/query validation helpers.
- `src/Rio.Experience/IExperienceStore.cs` - Stage 4 paging, base lookup, follow-up list/update, and correction port methods.
- `src/Rio.Persistence/SqliteExperienceStore.cs` - bounded paging selectors and authenticated continuation tokens for all list/child/search families, correction/follow-up transactions, replay/conflict audit parsing and writes, and transaction-safe deletion reuse.
- `src/Rio.Runtime/RuntimeServices.cs` - experience operation dispatch, v1/disabled gates, configured-scope checks, exact payload validation, handlers, serialized byte-budget page selection, health advertisement, typed sanitized error mapping, and content-free unexpected-error logging.
- `src/Rio.Runtime/ExperienceRuntime.cs` - internal store/options accessors for runtime composition and startup validation without changing public coordinator behavior.
- `src/Rio.Runtime/ExperienceServiceCollectionExtensions.cs` - startup `ExperienceRuntimeOptions.Validate()` so enabled configuration requires a valid scope.
- `tests/Rio.Runtime.IntegrationTests/ExperienceRuntimeIntegrationTests.cs` - test double `FlakyExperienceStore` updated for the extended `IExperienceStore` contract only.
- `docs/DEVELOPMENT_STATUS.md` - Stage 4 status, evidence, limitations and next-step updates.

Existing Stage 1-3 files, pre-existing staged changes, untracked files and documentation were preserved. No Git mutating command was run.

## C. Features and requirements

| Requirement | Status |
| --- | --- |
| Six additive IPC v2 operations with exact field names and wire enums | Implemented and tested |
| v1 operations/behavior and existing memory behavior preserved | Implemented and tested |
| Experience feature gating and advertisement only when enabled on v2 | Implemented and tested |
| Configured-scope binding with `scope_denied` before store access | Implemented and tested |
| Strict DTO validation: missing/unknown/duplicate keys, bad JSON/UTF-8 handled at transport/envelope, bad values, hashes, tokens, ranges | Implemented and tested |
| No client actor/role/ownership/authorization override accepted | Implemented and tested |
| `experience-list` filters before paging, deterministic ordering, projected summary only, token binding | Implemented and tested |
| `experience-get` exact single-section selector for all seven sections, deterministic child ordering, isolation | Implemented and tested |
| Child paging defaults/max 200, token binding to scope/experience/section, scalar section limit/token rejection | Implemented and tested |
| Actual serialized response byte ceiling, exact offsets, no truncation, sanitized `result_too_large` | Implemented and tested |
| `experience-delete` idempotent tombstone/audit, propagation, artifacts/memory preservation, conflict audit | Implemented and tested |
| `experience-correct` only summary + content-hash mutation, protection of all other fields including verification metadata | Implemented and tested |
| Correction optimistic concurrency, replay/conflict audit, no-op/stale/non-active/deleted/unknown handling, rollback | Implemented and tested |
| Follow-up transition matrix, terminal immutability, `expired` refusal, same-state edit rules | Implemented and tested |
| Follow-up immutable ownership/scope/source identity, text/due/priority validation, credential screening | Implemented and tested |
| Follow-up computed server version, concurrency, replay/conflict audit, runtime `decidedBy="owner"` provenance | Implemented and tested |
| Deletion while follow-up update races: serialized transaction with no dangling rows or content leaks | Implemented and tested |
| Content-free audit keys/details and no objective/summary/text/due/priority/path/secret leakage | Implemented and tested |
| Unexpected storage errors return generic `storage_error`; logs contain no content/secrets | Implemented and tested |
| No schema/migration/package/system changes; disposable SQLite tests only | Verified; none introduced |
| Owner manual black-box acceptance of Stage 4 | **Owner-reported pass** (23/23 `followup-update` assertions, including all `followup-update` cases; not independently re-executed by the coding agent); procedure in Stage 4 runbook; see `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md` |

## D. Dependencies

No NuGet packages were added, removed, upgraded or downgraded. No new project references were required for Stage 4 beyond the existing approved solution references.

## E. Environment/system changes

None. No live RIO database, backup, environment variable, registry, service, firewall rule, scheduled task, startup setting or system configuration was modified. Automated tests used disposable SQLite databases under the OS temp directory only.

## F. Tests

Commands were executed from `D:\RIO` against the final code tree on 2026-12-23 (continuation-token authentication correction included); documentation edits do not affect build or test inputs.

1. Restore:
   - Command: `dotnet restore Rio.sln --nologo`
   - Executed: yes
   - Result: succeeded; all projects were up to date for restore.
2. Full solution build:
   - Command: `dotnet build Rio.sln --no-restore --nologo -v q`
   - Executed: yes
   - Result: Build succeeded, 0 warnings, 0 errors.
3. Focused Stage 4 policy tests:
   - Command: `dotnet test tests\Rio.Experience.Tests\Rio.Experience.Tests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4PolicyTests"`
   - Executed: yes
   - Result: 32 passed, 0 failed, 0 skipped (theory cases included).
4. Focused Stage 4 persistence tests:
   - Command: `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4StoreTests"`
   - Executed: yes
   - Result: 8 passed, 0 failed, 0 skipped (including three continuation-token authentication adversarial regression tests).
5. Focused Stage 4 runtime/IPC tests:
   - Command: `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4IpcTests"`
   - Executed: yes
   - Result: 14 passed, 0 failed, 0 skipped (including authenticated-token tampering, cross-binding and restart `invalid_request` coverage).
6. Full solution tests:
   - Command: `dotnet test Rio.sln --no-build --nologo -v q`
   - Executed: yes
   - Result: 416 passed, 0 failed, 2 skipped.
   - Suites: Core 16 passed; Experience 65 passed; Agent 68 passed; Persistence 152 passed; Runtime integration 115 passed, 2 skipped.
   - Skipped: `AgentModelRuntimeIntegrationTests.LiveModelPlanningIsOptIn` (opt-in live-model placeholder) and `RealPhase3DatabaseCopyAcceptanceTests.RealPhase3DatabaseCopyAcceptance` (opt-in section 11.8 real-database acceptance harness). Neither was enabled or run.
7. Whitespace check:
   - Command: `git diff --check`
   - Executed: yes
   - Result: exit 0, no whitespace errors; only pre-existing CRLF line-ending advisories for already-present working-tree files were printed.

Stage 4 coverage includes the complete T1-T25 matrix in section L, using disposable SQLite stores and runtime fixtures. Existing Stage 1-3 suites and memory/v1 suites were re-executed in the full run and remained green.

## G. Errors and fixes

- During Stage 4 test compilation and hardening, the runtime test probe needed to be unsealed so the failing-store probe could inherit it, and several nullable collection projections needed null-forgiving assertions after exact DTO validation.
- The v1 rejection assertion initially compared against v2; the assertion was corrected to expect the echoed v1 protocol version and `unknown_operation`.
- The unknown-entity `experience-list` filter was aligned with the implemented projection contract: a successful empty list with `null` token rather than `not_found`; `followup-list` with an unknown/deleted/out-of-scope `experienceId` remains `not_found`.
- IPC fixtures were adjusted for required idempotent fixture seeding (`INSERT OR IGNORE`), optional omitted proactive `experienceId`, and repeated rich fixture follow-ups. Follow-up IPC assertions were ordered so idempotent replay occurs before state advancement, with later-state replay asserting `conflict`.
- The named-pipe byte-budget fixture was filtered to its tagged records so the separate oversized record could not block budgeted pages.
- `SelectFittingCount` was corrected to check whether the full candidate count fits first, because the last page drops the continuation token and can be smaller than a page with one fewer item; remaining counts are binary-searched. This keeps byte-budget selection exact without weakening the single-item `result_too_large` path.
- No unresolved build or test errors remain.

## H. Deviations

None from the approved Stage 4 contract. Implementation details that did not reopen the contract:

- Follow-up `version` uses the `followup-version-v1` length-prefixed canonical encoding over the fixed field order in specification section 4.3, with the existing `-:` null sentinel convention and lowercase SHA-256 hex output; it is computed by the server and never trusted from clients.
- Continuation tokens are compact base64url-encoded, store-bound payloads authenticated with HMAC-SHA-256 over the token version, family tag, binding fingerprint and offset (plus a 32-byte authentication tag), stay within the 512-character ASCII token rule, and bind scope/filter, scope/experience, or scope/experience/section as applicable. Verification uses constant-time tag comparison before any offset is parsed or trusted. The random 32-byte key is held only in memory per store/runtime instance (the runtime registers a singleton store), is never persisted or logged, and invalidates outstanding cursors on runtime restart/key rotation. Stage 2 `SearchAsync` shares the authenticated token path and preserves its query/result behavior; unsigned legacy tokens are rejected rather than silently accepted.
- Required nullable wire keys (`continuationToken`, follow-up `dueUtc`, and correction request summary fields) are explicitly never omitted; optional nullable result fields may be omitted by `ContractJson.Options` (`WhenWritingNull`) as permitted by the contract.
- Conflict audit event types are implementation-defined as approved: `experience.correct_conflict`, `followup.update_conflict`, and the existing `experience.delete_conflict`.
- `experience-list` with an unknown `entityId` filter returns a successful empty list and null token (matching filter semantics and tested); `followup-list` with an unknown/deleted/out-of-scope `experienceId` returns `not_found`.
- No new UI/CLI surface or follow-up/experience create IPC was added. Owner manual checks use the JSON named-pipe procedure in the Stage 4 runbook; owner manual acceptance was subsequently reported by the owner as 23/23 `followup-update` assertions passed (owner-reported evidence, not independently re-executed by the coding agent; see `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`).
- No Git add/commit/push/reset/clean/checkout/stash was performed.

## I. Security and privacy review

Checked:

- Experience IPC requires an explicit valid scope matching the configured `Experience:ScopeId`; mismatch returns `scope_denied` before any store access, and the store independently enforces existing-scope and same-scope joins/filters. Cross-scope IDs map to `not_found` without existence leakage.
- No request DTO accepts actor, role, approval, risk, trust, owner, grant, capability, `decidedBy`, immutable ownership/scope/source fields, timestamps, or audit fields; exact-field validation rejects unknown and duplicate keys.
- Continuation tokens are authenticated with HMAC-SHA-256 using a cryptographically random in-memory per-store/runtime-instance key; the key is not persisted, logged, placed in audit/SQLite/error messages, or exposed to clients. Full payload authentication covers token version/type, binding context and offset, tag comparison is constant-time, and decoded offsets are accepted only after authentication. Older unsigned/Base64-only tokens are rejected with sanitized `invalid_request`. Tests decode and structurally modify the payload (for example changing only the offset while preserving binding), modify tag/binding/auth-tag, truncate, corrupt Base64URL encoding, reuse tokens across scope/filter/experience/section/family, validate reuse on the same store, and verify rejection by a fresh store/runtime instance.
- Credential-like screening runs before persistence for correction summaries, follow-up text and priority; errors return fixed sanitized messages without echoing input, and tests assert no content in audit rows or logs.
- Audit details for correction, follow-up update, and conflict events contain only opaque IDs, scope, hashes/versions, changed field names, states, reason/operation IDs, fingerprints and timestamps. Tests inspect raw `AuditEvents.details_json` and verify objective/summary/follow-up/priority/due/secret markers are absent.
- Unexpected store failures return generic `storage_error` with a fixed message; runtime logs only request ID and exception type. Tests assert seeded failure text, paths and content markers never appear in logs.
- Transport-side framing limits remain unchanged; runtime returns sanitized `result_too_large` before `PipeProtocol` can replace a response with its generic oversized `internal_error`.
- Deletion preserves artifacts and non-matching memory rows, marks only same-scope derived `task_outcome` memory `source_deleted`, scrubs the retained deleted experience row, and retains FK integrity; deleted identities cannot be recreated or mutated normally.
- No live database or real backup was accessed. No secrets were added to repository files.

Not checked:

- No independent penetration test or arbitrary-secret detector improvement was performed; the existing `CredentialInputDetector` remains pattern-based and is not comprehensive.
- No prolonged multi-process contention or crash-injection soak test beyond targeted concurrent transaction tests and existing process/recovery suites was performed.
- No UI/CLI client beyond the runbook JSON-pipe examples and automated named-pipe tests was added or manually exercised by the coding agent.

## J. Manual black-box testing

None performed by the coding agent in Stage 4 beyond automated disposable-database runtime/IPC and named-pipe tests. The exact owner procedure, disposable-database startup commands, JSON named-pipe client examples, expected results and cleanup steps are in `docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md`. Owner-reported manual acceptance evidence is recorded in `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`: 23/23 `followup-update` assertions passed, including all `followup-update` cases. This is owner-reported evidence and was not independently re-executed or witnessed by the coding agent.

Automated named-pipe transport coverage was executed as part of `ExperienceStage4IpcTests` (including budgeted pages and sanitized oversized errors) and the existing transport suites in the full test run. Do not point manual checks at the live RIO database or backups.

## K. Remaining work and risks

- Owner manual acceptance of Stage 4 is recorded as owner-reported evidence: 23/23 `followup-update` assertions passed, including all `followup-update` cases; it was not independently re-executed by the coding agent. Phase 4 M1b is accepted and complete for its approved scope; the documented limitations below remain in place and were not fixed by closeout. Supporting evidence: `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`.
- No retrievable prior summary version exists inside immutable schema v2 by design. Correction keeps only content-free old/new hashes, changed field names and operation metadata; a future requirement for retrievable historical summaries/text would require an owner-approved schema migration.
- No UI/CLI experience client and no experience-create or follow-up-create IPC exists in Stage 4; follow-up manual updates require an existing in-scope follow-up (for example from a validated partial agent run or a disposable fixture).
- Expiry-by-time and completed/dismissed follow-up retention cleanup remain future M5/retention work; `expired` is system-owned and cannot be set through IPC.
- Heavy multi-process SQLite contention stress is not separately covered; targeted concurrent correction, follow-up update and delete/update race tests are covered on disposable databases.
- Two pre-existing opt-in tests remain skipped (`LiveModelPlanningIsOptIn` and `RealPhase3DatabaseCopyAcceptance`); neither was enabled.
- Continuation tokens/cursors are intentionally valid only for the store/runtime instance that issued them. Because the authentication key is memory-only and generated on store construction, a runtime restart (or a fresh store/key instance) invalidates previously issued cursors; clients must restart paging from the first page. No protected persistent key facility or cross-restart cursor continuity is claimed or needed for Stage 4.
- Existing Stage 1-3 limitations remain documented in `docs/DEVELOPMENT_STATUS.md` and prior Stage 3 report; Stage 4 does not claim M2-M6 behavior, retrieval/context assembly, artifact operations, approvals, proactive events, or real capabilities.

## L. Final acceptance matrix

### Specification section 10 acceptance criteria

| Criterion | Result | Evidence |
| --- | --- | --- |
| 1. Only the six approved operations added; none advertised/available while disabled or for v1; v1 and memory behavior compatible | Pass | `V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable`; full suite v1/memory regressions |
| 2. Strict exact-field v2 DTOs; required configured-scope binding; no client authorization overrides; cross-scope impossible | Pass | `StrictPayloadValidationRejectsMalformedAndUnauthorizedFields`, `ScopeMismatchIsDeniedBeforeAnyStoreAccess`, store scope-isolation tests |
| 3. Deterministic bounded list/sectioned get/follow-up list; actual 32,768-byte ceiling; deleted exclusion; no unbounded content; sanitized `result_too_large` | Pass | `ExperienceListFiltersPaginatesAndProjectsWithoutLeakingChildren`, `ExperienceGetReturnsExactSingleSectionsDeterministicallyAndIsolated`, `FollowUpListFiltersOrdersPaginatesAndIsolatesScopes`, `ByteBudgetPagingAndOversizedSingleItemsReturnSanitizedResults`, `NamedPipeTransportPreservesBudgetedPagesAndSanitizedOversizeErrors`, `ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest`, `ExperienceStage4StoreTests` authenticated-token tests |
| 4. `experience-delete` reuses accepted deletion/tombstone/propagation semantics | Pass | `DeletionPropagationAndIdempotencyWorkThroughIpc`; existing `ExperienceStoreTests` deletion suite in full run |
| 5. Correction changes only summaries/content hash, preserves verification metadata/children; follow-up matrix, immutable identity, computed version, owner marker, idempotency, content-free audit | Pass | `ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent`, `FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency`, `ExperienceStage4StoreTests`, `ExperienceStage4PolicyTests` |
| 6. No schema/migration/package/live-database/system change; disposable SQLite tests; full suite green with known 2 skips; audit/log leak assertions; `git diff --check` clean | Pass | Diff review; restore/build/tests/diff-check results in section F |
| 7. Documentation accurately reflects implemented state | Pass | This report, Stage 4 runbook, updated `docs/DEVELOPMENT_STATUS.md`, and closeout audit `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md` |

### Test matrix T1-T25

| # | Result | Evidence |
| --- | --- | --- |
| T1 | Pass | `V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable`; existing `RuntimeRequestHandlerTests`/`MemoryIpcTests` in full run |
| T2 | Pass | `V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable` (disabled advertisement/errors) |
| T3 | Pass | `V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable`; existing `NamedPipeServerTests.UnsupportedProtocolVersionReturnsTypedError(int)` and `PipeFrameTests` in full run |
| T4 | Pass | `ScopeMismatchIsDeniedBeforeAnyStoreAccess`; startup options validation in `V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable` |
| T5 | Pass | `StrictPayloadValidationRejectsMalformedAndUnauthorizedFields`; existing `NamedPipeServerTests.NamedPipeReturnsTypedErrorsForMalformedJsonAndOversizedPrefix`, `PipeFrameTests.InvalidUtf8FrameIsRejected`, `ExperienceStage4PolicyTests` |
| T6 | Pass | `CredentialLikeInputIsRejectedWithoutEchoAuditOrStoredMutation`; `ExperienceStage4PolicyTests.CorrectionAndFollowUpUpdateValidateBoundsAndCredentials` |
| T7 | Pass | `StrictPayloadValidationRejectsMalformedAndUnauthorizedFields`, `UnexpectedStoreFailureReturnsSanitizedStorageErrorWithoutContent`; transport frame tests |
| T8 | Pass | `ExperienceListFiltersPaginatesAndProjectsWithoutLeakingChildren`; existing `ExperienceStoreTests` search/filter tests |
| T9 | Pass | `ExperienceListFiltersPaginatesAndProjectsWithoutLeakingChildren`; `ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest`; `ExperienceStage4StoreTests.BoundedSearchAndChildPagesBindTokensAndReturnExactOffsets` and `ExperienceListAndFollowUpListTokensAreAuthenticatedAndBound` |
| T10 | Pass | `ByteBudgetPagingAndOversizedSingleItemsReturnSanitizedResults`, `NamedPipeTransportPreservesBudgetedPagesAndSanitizedOversizeErrors` |
| T11 | Pass | `ExperienceGetReturnsExactSingleSectionsDeterministicallyAndIsolated`; store persistence tests |
| T12 | Pass | `ExperienceGetReturnsExactSingleSectionsDeterministicallyAndIsolated` (child paging/tokens), `ByteBudgetPagingAndOversizedSingleItemsReturnSanitizedResults` (single/non-child too large), `ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest`, `ExperienceStage4StoreTests.ExperienceGetChildTokensAreAuthenticatedBoundAndSectionScoped` |
| T13 | Pass | `DeletionPropagationAndIdempotencyWorkThroughIpc`; existing `ExperienceStoreTests` deletion suite |
| T14 | Pass | `DeletionPropagationAndIdempotencyWorkThroughIpc`; existing store deletion idempotency/conflict/rollback tests |
| T15 | Pass | `DeletionPropagationAndIdempotencyWorkThroughIpc` (deleted reads/corrections/updates `not_found`, proactive follow-up survives/updatable); existing deleted-identity tests |
| T16 | Pass | `ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent`; `ExperienceStage4StoreTests.CorrectionTransactionPreservesImmutableStateAndAuditsWithoutContent` |
| T17 | Pass | `ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent`; `ExperienceStage4StoreTests` correction validation/scope/status cases; policy tests |
| T18 | Pass | `ExperienceStage4StoreTests.CorrectionTransactionPreservesImmutableStateAndAuditsWithoutContent` (replay/conflict/rollback), `ConcurrentCorrectionsAndFollowUpUpdatesHaveExactlyOneWinner` |
| T19 | Pass | `FollowUpListFiltersOrdersPaginatesAndIsolatesScopes`; `ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest`; `ExperienceStage4StoreTests.BoundedSearchAndChildPagesBindTokensAndReturnExactOffsets`, `ExperienceListAndFollowUpListTokensAreAuthenticatedAndBound`, `AuthenticatedTokensWorkOnSameStoreAndFailAfterRuntimeRestart`; byte-budget follow-up test |
| T20 | Pass | `ExperienceStage4PolicyTests.FollowUpTransitionMatrixMatchesApprovedContract`; `ExpiredIsNeverClientSettableOrReachable`; `FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency` |
| T21 | Pass | `ExperienceStage4PolicyTests`; `FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency`; strict DTO tests rejecting `decidedBy`/immutable fields |
| T22 | Pass | `ExperienceStage4StoreTests.FollowUpTransactionEnforcesVersionMatrixAndContentFreeAudit` (replay/conflict/rollback), `ConcurrentCorrectionsAndFollowUpUpdatesHaveExactlyOneWinner`; IPC concurrency test |
| T23 | Pass | `ExperienceStage4StoreTests.DeleteRacingFollowUpUpdateSerializesWithoutDanglingRows` |
| T24 | Pass | Raw audit assertions in `ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent`, `FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency`, `ExperienceStage4StoreTests`, and deletion audit assertions |
| T25 | Pass | `UnexpectedStoreFailureReturnsSanitizedStorageErrorWithoutContent` and log assertions in Stage 4 IPC tests; build 0 warnings/0 errors; full suite 416 passed/2 skipped |
