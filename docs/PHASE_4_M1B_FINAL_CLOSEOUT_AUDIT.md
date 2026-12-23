# RIO - Phase 4 M1b Final Closeout Audit

- Date: 2026-12-23
- Audit type: Read-only M1b closeout / requirement reconciliation
- Baseline commit: `2746ada9bdad8f0c24fc19d2fd870e8cfb27f721` (`feat: checkpoint RIO through Phase 4 M1b Stage 4`)
- Audited scope: Phase 4 M1b experience history foundation - Stages 1 through 4
- Output: This report only; no source, test, status, roadmap, decision, schema, or runbook file was modified.

## A. Executive verdict

**Verdict: COMPLETE for the approved Phase 4 M1b experience-history scope, with no M1b blocker identified.**

The implementation, automated tests, source inspection, and owner-reported manual acceptance together satisfy the approved M1b contract (Phase 4 specification sections 7.5, 16.2 and 17; D-020; D-022; Stage 4 specification and acceptance criteria). All four M1b stages were audited as a single deliverable rather than treating prior stage acceptance as proof of M1b completion.

The verdict is qualified by two non-code evidence/documentation facts:

1. The Stage 4 manual black-box acceptance is **owner-reported** (23 assertions passed, including all `followup-update` cases). It is recorded in this audit from the owner-provided closeout context; the auditor did not re-execute the manual procedure or inspect an acceptance transcript/log in the repository.
2. The checked-in status documents still say Stage 4 owner acceptance is pending and M1b is in progress (`docs/DEVELOPMENT_STATUS.md`, `docs/PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md`, and `docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md`). This read-only audit was instructed not to update them. Synchronizing those documents is required before an external phase-closure announcement, but it is a documentation/provenance action, not an unimplemented M1b capability.

No canonical M1b blocker was found. Every listed known limitation is classified in section F as accepted/documented, deferred to another milestone, or unnecessary for the approved M1b contract.

## B. Authority, scope and reconciliation

Authoritative inputs reviewed:

- `AGENTS.md`, `docs/IMPLEMENTATION_PROTOCOL.md`, `docs/ROADMAP.md`, `docs/DEVELOPMENT_STATUS.md`
- `docs/architecture/PHASE_4_SPECIFICATION.md` (sections 4-9, 15, 16.2, 17-19, especially 7.5, 16.2 and 17.4-17.5)
- `docs/architecture/PHASE_4_M1B_STAGE_4_SPECIFICATION.md` (contract, DTOs, transition matrix, audit rules, T1-T25, acceptance criteria and limitations)
- `docs/DECISIONS.md` (D-020 architecture lock and D-022 Stage 4 decisions)
- `docs/PHASE_4_M1B_STAGE_2_IMPLEMENTATION_REPORT.md`, `docs/PHASE_4_M1B_STAGE_3_IMPLEMENTATION_REPORT.md`, `docs/PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md`
- `docs/operations/PHASE_4_M1B_STAGE_2_RUNBOOK.md`, `docs/operations/PHASE_4_M1B_STAGE_3_RUNBOOK.md`, `docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md`
- Implementation and tests listed in section J.

Boundary decisions:

- **M1b only.** Experience domain/contracts (Stage 1), immutable-schema-v2 SQLite persistence (Stage 2), runtime terminal-task experience integration and partial-experience follow-ups (Stage 3), and additive IPC v2 experience/follow-up controls (Stage 4).
- **Not M1b requirements.** Artifact registry/operations (M1c), retrieval ranking/context assembly/embeddings (M2), public continuity/recovery workflow (M3), approvals/capability grants (M4), proactive-event engine/retention automation (M5), hardening/real capabilities (M6). Missing M1c/M2+ behavior is not counted as an M1b gap.
- **No experience-create or follow-up-create IPC.** D-022 approves exactly six additive IPC v2 operations (`experience-list`, `experience-get`, `experience-delete`, `followup-list`, `followup-update`, `experience-correct`). Creation remains terminal-task/runtime-owned or persistence-API-mediated for fixtures. Their absence is intentional, not a defect.
- **No live data access.** No live RIO database, backup, or other personal data was accessed. Automated evidence is disposable SQLite temp-database testing only.
- **No Git mutation.** No add, commit, push, reset, clean, checkout, or stash was performed.

Documentation reconciliation findings:

- `DEVELOPMENT_STATUS.md` lines describing Stage 4 acceptance as pending and M1b as not complete are stale relative to the owner-reported manual acceptance. `PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md` sections A/K/L and the Stage 4 runbook carry the same pre-acceptance status.
- The Stage 3 report's original "all experiences have empty follow-ups" statement was explicitly superseded within that report by the partial-experience follow-up correction. The corrected behavior is what the code and current `DEVELOPMENT_STATUS.md` describe, and it is what this audit verified.
- Stage 2's "no experience edit/correction contract" and later IPC absence statements are historical stage boundaries; D-022 and Stage 4 now supply the approved correction and control operations. This is normal stage progression, not a contradiction.
- Implementation-defined conflict audit event names (`experience.delete_conflict`, `experience.correct_conflict`, `followup.update_conflict`) and the unknown-entity filter result semantics are documented and permitted implementation details under the Stage 4 contract.

## C. Freshly observed automated and repository verification

These checks were executed by the auditor from `D:\RIO` against the audited code tree before creating this report:

| Command | Observed result |
| --- | --- |
| `git status --short` | Clean working tree; no modified or untracked files before this report. |
| `git log -1 --oneline` | `2746ada feat: checkpoint RIO through Phase 4 M1b Stage 4` (full HEAD noted above). |
| `dotnet restore Rio.sln` | Succeeded; all projects were up to date for restore. |
| `dotnet build Rio.sln --no-restore` | **Build succeeded, 0 Warning(s), 0 Error(s)** (elapsed 00:00:05.86). |
| `dotnet test Rio.sln --no-build` | **416 passed, 0 failed, 2 skipped.** Breakdown: Rio.Core.Tests 16; Rio.Experience.Tests 65; Rio.Agent.Tests 68; Rio.Persistence.Tests 152; Rio.Runtime.IntegrationTests 115 passed / 2 skipped. |
| `git diff --check` | Exit 0; no whitespace errors. |

Skipped tests (neither is an M1b requirement; both are pre-existing opt-in tests and were intentionally not enabled):

- `Rio.Runtime.IntegrationTests.RealPhase3DatabaseCopyAcceptanceTests.RealPhase3DatabaseCopyAcceptance` - opt-in section 11.8 real-database-copy acceptance harness; M0 evidence, not M1b.
- `Rio.Runtime.IntegrationTests.AgentModelRuntimeIntegrationTests.LiveModelPlanningIsOptIn` - opt-in live-model placeholder.

Freshly observed automated verification is distinct from historical stage-report claims and from owner-reported manual acceptance. The fresh full-suite result matches the final Stage 4 documented result (416 passed, 0 failed, 2 skipped). The report file created after these commands is documentation-only and does not enter build/test inputs.

## D. 16-area requirement-by-requirement matrix

| # | Requirement area | Contract expectation | Implementation evidence | Automated / documented evidence | Result |
| --- | --- | --- | --- | --- | --- |
| 1 | M1b domain model, contracts and validation policy | Typed experience, outcomes, status, sensitivity, retention, trust, decisions, follow-ups, entity/artifact links, queries/pages and typed errors; strict wire enums; bounded UTF-8/ID/hash/credential validation | `src/Rio.Experience/ExperienceTypes.cs`, `IExperienceStore.cs`, `ExperienceExceptions.cs`, `ExperiencePages.cs`, `ExperiencePolicy.cs`; `src/Rio.Contracts/ExperienceContracts.cs` | `ExperiencePolicyTests`, `ExperienceStage4PolicyTests`; Experience suite 65 passed | **PASS** |
| 2 | Immutable schema v2 compatibility and no migration/package/system change | Use existing schema v2 tables/indexes/FKs; no schema change, migration, new package, or system setting for M1b | `src/Rio.Persistence/SchemaV2.cs`; `SqliteExperienceStore.cs` SQL; Stage 2/3/4 reports; project files inspected | Source/report inspection; clean restore/build; full suite; no migration files added for M1b | **PASS** |
| 3 | Experience creation, idempotency, identity and audit | One experience per `task_id`; same ID across differing attempt IDs; exactly one `experience.created:<task_id>`; mismatch/retry diagnostics content-free; `objective_hash` non-unique and never merges; all terminal outcomes representable | `SqliteExperienceStore.RecordAsync`, `LoadExperienceAsync`, `ComputeContentHash`, `InsertAuditAsync`; `ExperiencePolicy.ValidateDraft`; `ExperienceRuntime.RecordTerminalTaskAsync` | `ExperienceStoreTests.RecordPersistsFullExperienceRelationshipsAndContentFreeAudit`, `EveryTerminalOutcomeIsPersistedAndObjectiveHashDefaultsToExactTextHash`, `RecordIsIdempotentForTaskAcrossAttemptIdsAndChildrenAreNotDuplicated`, `IdentityMismatchAuditsOnlyHashesAndTimestampsWithoutReplacingOriginal`, `FindSimilarReturnsNonUniqueObjectiveHashCandidatesWithinScopeAndLimit`, `ConcurrentCreationAttemptsForSameTaskReturnOneExperience`; `ExperienceRuntimeIntegrationTests.AllTerminalOutcomesCreateExactlyOneExperienceWithAccurateTimestamps`, `DuplicateCallbacksWithDifferentAttemptIdsReturnTheSameExperienceAndOneCreationEvent`, `IdenticalObjectivesRemainDistinctIndependentlyRetrievableExperiences`, `RetryWithChangedTaskObjectivePreservesOriginalExperienceAndAuditsMismatch` | **PASS** |
| 4 | Runtime terminal-task lifecycle integration and disabled-by-default behavior | Record experience on terminal completion/cancellation/failure/interruption/partial outcomes; preserve objective/identity/timestamps; disabled mode writes no experience/scope/audit rows and preserves previous runtime behavior | `ExperienceRuntimeCoordinator` (`InitializeAsync`, `RecordTerminalTaskAsync`, `MarkPendingAsync`, `MapOutcome`, summary builders); `RuntimeServices` submission/cancellation/worker hooks; `AgentRuntime` worker hooks; `ExperienceServiceCollectionExtensions.AddRioExperience`; `Program`; `appsettings.json` (`Experience:Enabled=false`) | `ExperienceRuntimeIntegrationTests.QueuedCancellationIsMarkedAndRecordedIdempotentlyThroughTheRequestHandler`, `RunningTaskCancellationThroughWorkerCreatesCanceledExperience`, `WorkerFailureCreatesTaskLevelFailedExperienceWithoutRawProviderError`, `MissingOrUntrustedAgentReportsStillCreateValidTaskLevelExperiences`, `ExperienceStoreFailureKeepsTaskSucceededLogsErrorAndReconcilesAfterRestart`, `DisabledRecordingPreservesExistingRuntimeBehaviorAndWritesNoDomainRows`, `CompositionRootRegistersExperienceServicesAndValidatesConfiguration` | **PASS** |
| 5 | Crash recovery, startup reconciliation and pending markers | Recover terminal tasks lacking an experience; idempotently retry; do not recreate deleted identities; preserve retryable markers; document pre-enablement and marker-window limits | `ExperienceRuntimeCoordinator.InitializeAsync`, `MarkPendingAsync`, `ReconcileAsync`, `RecordCoreAsync`; `IExperienceLifecycleJournal`; `SqliteExperienceLifecycleJournal` over existing `AuditEvents`; `RuntimeInitializationService` initialization order | `ExperienceRuntimeIntegrationTests.FailedCreationWithoutPriorMarkerStillLeavesRetryableMarkerAndReconciles`, `ExperienceStoreFailureKeepsTaskSucceededLogsErrorAndReconcilesAfterRestart`, `StartupRecoveryMarksNonTerminalTaskInterruptedAndRecordsOneExperience`, `StartupReconciliationRetriesTerminalTaskAfterCrashBeforeExperienceRecord`, `DeletedExperienceIsNotRecreatedByRetryOrReconciliation`, `TerminalTaskCompletedBeforeEnablementIsNotAutomaticallyBackfilled`; `ExperienceStoreTests.DeletedTaskIdentityCannotBeRecreatedAndDeletedContentIsScrubbed` | **PASS** with documented limitations L1-L2, L4 |
| 6 | Agent-report outcome mapping, partial-experience follow-ups and non-leakage | Map validated agent report to verified outcome/summary; partial experiences create open follow-ups only from validated unfinished step states, with factual text and no raw report/error/transcript leakage; decisions not invented | `ExperienceRuntimeCoordinator.MapOutcome`, `BuildAgentExecutionSummary`, `BuildAgentOutcomeSummary`, `BuildPartialFollowUps` (only `Pending`, `Failed`, `VerificationFailed`, `Skipped`, `AwaitingApproval`; `SourceKind=experience`, `SourceRef=<stepId>`, scope-bound, `Priority="unspecified"`, no due/decider); `ExperiencePolicy` validation | `ExperienceRuntimeIntegrationTests.AgentReportsMapToVerifiedExperienceOutcomesWithoutLeakingRawReportData`, `PartialExperienceCreatesOpenFollowUpForUnfinishedStep`, `PartialExperienceMixedStepsCreatesFollowUpsOnlyForUnfinishedWork`, `PartialExperienceWithOnlyVerifiedOrSucceededStepsCreatesNoFollowUps`, `OutcomeUnknownStepIsNotTreatedAsCompletedOrUnfinishedFollowUp`, `MissingOrMalformedReportsCreateNoInventedFollowUps`, `ForeignOrUntrustedReportsCreateNoFollowUps`, `DuplicateCallbacksDoNotDuplicatePartialFollowUps`, `RetryWithDifferentAttemptIdPreservesTaskIdempotencyAndOriginalFollowUps`, `DeletingPartialExperienceRemovesOwnedFollowUpsAndKeepsDeletionBehaviorIntact` | **PASS** |
| 7 | Durable persistence, scope isolation and relationship integrity | Require existing scope; reject cross-scope/unknown relationships; persist decisions/follow-ups/same-scope entity and artifact links transactionally; preserve artifacts and memory; no dangling FKs | `SqliteExperienceStore.RecordAsync`, `LoadExperienceAsync`, `PopulateRelatedAsync`, `RequireScopeAsync`, `RequireExperienceAsync`, `RequireEntityAsync`, `RequireArtifactAsync`, `EnsureForeignKeyIntegrityAsync`; `ExperiencePolicy.ValidateDraft`, `ValidateDecisionDraft`, `ValidateFollowUpDraft`, link validators | `ExperienceStoreTests.RecordPersistsFullExperienceRelationshipsAndContentFreeAudit`, `RecordRequiresExistingScopeAndSameScopeRelationshipsAndRollsBackOnFailure`, `QueriesAndMutationsRequireExistingScopeAndDoNotLeakAcrossScopes`, `DecisionsAndFollowUpsPersistWithBoundsAndDoNotConvertPendingSteps`, `SchemaV2ConstraintsAndIndexesSupportExperienceGuarantees`; `ExperienceStage4StoreTests.DeleteRacingFollowUpUpdateSerializesWithoutDanglingRows` | **PASS** |
| 8 | Store search, filtering, deterministic ordering and bounded paging | Filters applied before pagination; deterministic order; deleted rows excluded; store-issued tokens bound to scope/filter or scope/experience/section; exact offset selection with no silent truncation | `SqliteExperienceStore.SearchBoundedAsync`, `GetBaseAsync`, `GetDecisionPageAsync`, `GetFollowUpPageAsync`, `GetEntityLinkPageAsync`, `GetArtifactLinkPageAsync`, `ListFollowUpsAsync`, `ApplyPageSelection`, `ComputeFilterFingerprint`, `ComputeBindingFingerprint`, `ComputeFollowUpFilterFingerprint` | `ExperienceStoreTests.SearchFiltersBeforePaginationOrdersDeterministicallyAndRejectsTokenReuse`, `ExperienceStage4StoreTests.BoundedSearchAndChildPagesBindTokensAndReturnExactOffsets`; Stage 4 IPC list/get/follow-up tests | **PASS** |
| 9 | Additive IPC v2 surface, protocol negotiation, feature gating and health | Exactly six approved operations added only for negotiated v2 when `Experience:Enabled=true` with valid configured scope; v1 retains only four original operations; disabled returns `feature_disabled` and advertises nothing new; health unchanged for v1 | `src/Rio.Contracts/Protocol.cs` (`ExperienceOperations`, `IsExperienceOperation`, `GetSupportedOperations`, error codes); `RuntimeServices.HealthAsync`, `ExperienceOperationAsync`, `CheckConfiguredExperienceScope`; `ExperienceRuntimeOptions.Validate`; `ExperienceServiceCollectionExtensions` | `ExperienceStage4IpcTests.V1RegressionAndFeatureGatingKeepExperienceOperationsUnavailable`, `ScopeMismatchIsDeniedBeforeAnyStoreAccess`; existing `RuntimeRequestHandlerTests`/`MemoryIpcTests` in full suite; `ExperienceRuntimeIntegrationTests.CompositionRootRegistersExperienceServicesAndValidatesConfiguration` | **PASS** |
| 10 | Strict IPC request validation, authorization boundary and sanitized errors/logging | Exact-field validation incl. required nullable keys, duplicate/unknown rejection, strict enum/hash/token/range checks; scope must match configured `Experience:ScopeId` before store access; no client actor/role/owner/decidedBy/immutable field override; typed sanitized errors; content-free logs | `RuntimeServices.TryPayloadExact` call sites, all six experience handlers, `CheckConfiguredExperienceScope`, `EnsureExperienceFits`, exception mapping; `ExperiencePolicy.ValidateExperienceGet`, `ValidateFollowUpQuery`, `ValidateCorrection`, `ValidateFollowUpUpdate`, `ValidateLowercaseHash`, `EnsureNoCredentialLikeContentForIpc`; `ExperienceContracts` exact DTOs | `ExperienceStage4IpcTests.StrictPayloadValidationRejectsMalformedAndUnauthorizedFields`, `CredentialLikeInputIsRejectedWithoutEchoAuditOrStoredMutation`, `UnexpectedStoreFailureReturnsSanitizedStorageErrorWithoutContent`; `ExperienceStage4PolicyTests.CorrectionAndFollowUpUpdateValidateBoundsAndCredentials`, `CorrectionAndFollowUpInputsRejectMalformedHashesAndTokens` | **PASS** |
| 11 | Response byte ceiling, exact page fitting and authenticated continuation tokens | Serialized response <= `Protocol.MaxResultBytes` (32,768 UTF-8 bytes); exact fitting without truncation; single item/non-child section that cannot fit returns sanitized `result_too_large`; tokens HMAC-SHA-256 authenticated over version/tag/binding/offset, constant-time tag check, 512-char bound; tampered/wrong-binding/unsigned tokens rejected | `RuntimeServices.SelectFittingCount`, `EnsureExperienceFits`, `BuildExperience*Envelope`, `BuildFollowUpListEnvelope`, page handlers; `Protocol.MaxResultBytes`; `ContinuationTokenProtector`; `SqliteExperienceStore.EncodeCompactToken`, `DecodeCompactToken`, `ApplyPageSelection` | `ExperienceStage4IpcTests.ByteBudgetPagingAndOversizedSingleItemsReturnSanitizedResults`, `NamedPipeTransportPreservesBudgetedPagesAndSanitizedOversizeErrors`, `ContinuationTokenTamperingAndRuntimeRestartReturnInvalidRequest`; `ExperienceStage4StoreTests.ExperienceListAndFollowUpListTokensAreAuthenticatedAndBound`, `ExperienceGetChildTokensAreAuthenticatedBoundAndSectionScoped`, `AuthenticatedTokensWorkOnSameStoreAndFailAfterRuntimeRestart` | **PASS** with accepted token-restart limitation L10 |
| 12 | Experience inspection (`experience-list`, `experience-get`) | Filtered/paginated summary list with only safe projection; seven exact single-section get selectors (`overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`); deterministic child ordering; artifact output limited to link identity/role; deleted/unknown/out-of-scope behavior | `RuntimeServices.ExperienceListAsync`, `ExperienceGetAsync`, `ToExperienceSummary`, `ToDecisionView`, `ToEntityLinkView`, `ToArtifactLinkView`, section envelope builders; `SqliteExperienceStore.GetAsync`, `GetBaseAsync`, child page methods; `ExperiencePages` records | `ExperienceStage4IpcTests.ExperienceListFiltersPaginatesAndProjectsWithoutLeakingChildren`, `ExperienceGetReturnsExactSingleSectionsDeterministicallyAndIsolated`, `FollowUpListFiltersOrdersPaginatesAndIsolatesScopes`; `BoundedSearchAndChildPagesBindTokensAndReturnExactOffsets` | **PASS** |
| 13 | Experience correction (`experience-correct`) | Change only `executionSummary`, `outcomeSummary`, `decisionSummary` and derived `contentHash`; require `expectedContentHash` optimistic concurrency; reject no-op/stale/non-active/deleted/credential-like input; preserve objective/identity/scope/timestamps/verification/provenance/children; transactional content-free `experience.corrected` / `experience.correct_conflict` audit; idempotent replay | `RuntimeServices.ExperienceCorrectAsync`; `ExperiencePolicy.ValidateCorrection`; `SqliteExperienceStore.CorrectAsync`, `ComputeCorrectionFingerprint`, `AuditCorrectionConflictAsync`, `ParseCorrectionAudit` | `ExperienceStage4PolicyTests.CorrectionAndFollowUpUpdateValidateBoundsAndCredentials`, `CorrectionAndFollowUpInputsRejectMalformedHashesAndTokens`; `ExperienceStage4StoreTests.CorrectionTransactionPreservesImmutableStateAndAuditsWithoutContent`, `ConcurrentCorrectionsAndFollowUpUpdatesHaveExactlyOneWinner`; `ExperienceStage4IpcTests.ExperienceCorrectIpcPreservesProtectedFieldsAndAuditsWithoutContent` | **PASS** with accepted no-history limitation L7 |
| 14 | Experience deletion and propagation (`experience-delete`) | Idempotent operation-ID delete; remove owned decisions/follow-ups/entity/artifact links plus experience-owned embeddings/FTS rows; preserve artifacts and non-derived memory; mark same-scope `task_outcome` derived memory `source_deleted`; scrub retained tombstone; reject deleted identity recreation; audit operation conflict idempotently and roll back on audit/propagation failure; no dangling FKs | `RuntimeServices.ExperienceDeleteAsync`; `ExperiencePolicy.ValidateOperationId`, `ValidateReasonCode`; `SqliteExperienceStore.DeleteAsync`, `DeleteExperienceDerivedRowsAsync`, `EnsureForeignKeyIntegrityAsync`, `AuditDeletionConflictAsync`, `TryParseMatchingPriorDeletion`, `RecordAsync` deleted identity guard | `ExperienceStoreTests.DeletionRemovesOwnedRowsPreservesArtifactsAndFlagsOnlyDerivedMemory`, `DeletionIsIdempotentByOperationIdAndRejectsReusedIdsWithDifferentParameters`, `DeletedTaskIdentityCannotBeRecreatedAndDeletedContentIsScrubbed`, `DeletionConflictsAreAuditedIdempotentlyWithoutChangingTombstone`, `DeletionConflictAuditFailureIsNotSilentlyIgnored`, `DeletionRollsBackAllPropagationWhenFinalDeleteFails`; `ExperienceStage4IpcTests.DeletionPropagationAndIdempotencyWorkThroughIpc`; `ExperienceRuntimeIntegrationTests.DeletingPartialExperienceRemovesOwnedFollowUpsAndKeepsDeletionBehaviorIntact`, `DeletedExperienceIsNotRecreatedByRetryOrReconciliation` | **PASS** |
| 15 | Follow-up listing and update (`followup-list`, `followup-update`) | List filters/pages/isolates; update enforces transition matrix (`open -> accepted/dismissed/completed`, `suggested -> accepted/dismissed`, `accepted -> completed/dismissed`, terminal no outgoing), same-state edits require editable change, immutable identity/ownership/scope/source, `expired` system-owned; runtime assigns `decidedBy="owner"` only on transitions to accepted/dismissed/completed; server-computed opaque deterministic `followup-version-v1`; optimistic concurrency; content-free `followup.updated` / `followup.update_conflict`; replay/idempotency; serialized delete/update race | `RuntimeServices.FollowUpListAsync`, `FollowUpUpdateAsync`, `ToFollowUpView`; `ExperiencePolicy.ValidateFollowUpQuery`, `ValidateFollowUpUpdate`, `IsAllowedFollowUpTransition`, `ComputeFollowUpVersion`, `ValidateLowercaseHash`; `SqliteExperienceStore.ListFollowUpsAsync`, `UpdateFollowUpAsync`, `ApplyPageSelection`, `ComputeFollowUpFilterFingerprint`, `ComputeFollowUpUpdateFingerprint`, `AuditFollowUpConflictAsync`, `ParseFollowUpUpdateAudit` | `ExperienceStage4PolicyTests.FollowUpTransitionMatrixMatchesApprovedContract`, `ExpiredIsNeverClientSettableOrReachable`, `FollowUpVersionIsDeterministicOpaqueAndDistinguishesNullFromEmpty`; `ExperienceStage4StoreTests.FollowUpTransactionEnforcesVersionMatrixAndContentFreeAudit`, `ConcurrentCorrectionsAndFollowUpUpdatesHaveExactlyOneWinner`, `DeleteRacingFollowUpUpdateSerializesWithoutDanglingRows`, `ExperienceListAndFollowUpListTokensAreAuthenticatedAndBound`; `ExperienceStage4IpcTests.FollowUpListFiltersOrdersPaginatesAndIsolatesScopes`, `FollowUpUpdateIpcEnforcesMatrixActorProvenanceIdempotencyAndConcurrency` | **PASS** with deferred retention limitation L8 |
| 16 | Verification, privacy/security review, documentation and owner acceptance | Full suite green with known opt-in skips; disposable SQLite tests; audit/log privacy and sanitized errors; accurate reports/limitations; owner manual acceptance completed and evidenced; no live DB/system change | Fresh restore/build/test/diff-check observed in section C; security review section E; Stage 4 report/runbook; owner-reported 23-assertion manual acceptance in section G | 416 passed / 0 failed / 2 skipped; focused Stage 4 coverage via 32 policy + 8 store + 14 IPC tests reported and included in full run; owner manual acceptance reported as passed; stale checked-in status documents flagged in section H | **PASS** with non-blocking documentation sync action |

## E. Security and privacy review

Checked in source, tests, and reports:

- **Authorization and scope boundary:** every experience IPC request requires a configured, valid `Experience:ScopeId` match before store access; mismatch returns `scope_denied`. The store independently requires existing scopes and same-scope joins/filters; cross-scope or unknown targets map to `not_found` without existence leakage. No request DTO accepts actor, role, owner, approval, grant, capability, `decidedBy`, immutable ownership/scope/source, timestamps, or audit fields.
- **Strict parsing and validation:** exact payload fields with required nullable keys, duplicate/unknown rejection, UTF-8/text-length bounds, ID/hash/token/range checks, strict wire enum spelling, and malformed JSON/UTF-8 handled at transport/envelope. Credential-like screening runs before persistence for correction summaries, follow-up text, and priority; errors return fixed sanitized messages without echoing input.
- **Continuation-token integrity:** tokens are opaque Base64URL payloads authenticated with HMAC-SHA-256 using a cryptographically random in-memory per-store/runtime-instance key. The MAC covers token version, family tag, binding fingerprint (scope/filter or scope/experience/section), and exact offset. Tag verification is constant-time and occurs before decoded offsets are trusted; truncated, malformed, non-canonical, tampered, cross-scope, cross-filter, cross-section, cross-family, and unsigned legacy tokens are rejected with sanitized `invalid_request`. The key is not persisted to SQLite, audit, logs, or error messages.
- **Audit and log minimization:** correction, follow-up update, conflict, deletion, identity-mismatch, creation, and retry audit details contain opaque IDs, hashes/versions, state/field names, operation IDs, fingerprints, and timestamps as applicable - no objective, summary, follow-up text, due date, priority text, raw report, path, or secret markers. Runtime logs record request/task identity and exception type only; sanitized error responses contain no seeded content or exception messages. Tests inspect raw `AuditEvents.details_json` and logger output for forbidden markers.
- **Deletion propagation and integrity:** owned child/link/derived rows are removed transactionally; retained experience rows are scrubbed and preserve only opaque identity/status/retention/timestamps needed by schema constraints; artifacts and non-derived memory remain; only same-scope derived `task_outcome` memory is marked `source_deleted`; `PRAGMA foreign_key_check` is clean; failed propagation/audit roll back.
- **Transport:** response budget is enforced against actual serialized response size before transport framing, with sanitized `result_too_large` rather than silent truncation or generic internal errors. Named-pipe frame tests cover invalid UTF-8/framing/oversized limits.

Not independently checked / not claimed:

- No independent penetration test, threat-model update, or comprehensive secret/DLP detector validation was performed. `CredentialInputDetector` remains pattern-based and is not a comprehensive secret scanner.
- No prolonged multi-process SQLite contention or crash-injection soak test beyond targeted concurrency/rollback tests and existing recovery suites was performed.
- No live database, real backup, production model, real Windows capability, or external action was exercised or authorized.
- No owner manual acceptance transcript was independently observed by the auditor; see section G for the owner-reported evidence and its separation from automated verification.

## F. Limitation classification

Classification categories: **Blocker**, **Accepted/documented limitation**, **Deferred to another milestone**, **Unnecessary for approved M1b scope**.

| ID | Known limitation / observation | Classification | Basis and closeout effect |
| --- | --- | --- | --- |
| L1 | Terminal tasks completed before `Experience:Enabled=true` are not automatically backfilled | **Accepted/documented limitation** | Explicit Phase 4 specification section 7.5 limitation; tested by `TerminalTaskCompletedBeforeEnablementIsNotAutomaticallyBackfilled`. Not a failure of enabled-mode behavior. |
| L2 | Pending marker is written best-effort before terminal transition; if that write fails and the process crashes after terminal commit before an experience attempt/fallback marker, that task can remain without an experience until a later retryable attempt | **Accepted/documented limitation** | Disclosed in Stage 3 report and `DEVELOPMENT_STATUS.md`; ordinary failure/restart paths and fallback markers are tested. Narrow residual crash window; owner should explicitly acknowledge acceptance in closure records. No observed failure and no broader work required for M1b contract as documented. |
| L3 | `needs_review` coordinator/reconciliation handling is present but no current public task-lifecycle transition path reaches it | **Deferred to another milestone** | Belongs to M3/M4 continuity/approval workflow; Stage 3 report records it as unreachable in current scope and not directly tested. Not an M1b blocker. |
| L4 | Startup reconciliation processes at most 1,000 unresolved task IDs per run | **Accepted/documented limitation** | Explicit bounded batching in Stage 3; larger unresolved sets are handled over subsequent startup/reconciliation runs. No correctness loss. |
| L5 | Automatic decisions remain empty because no verified decision source exists in current task/agent-report contract | **Accepted/documented limitation** | No content is invented; decisions are persisted/viewable when supplied through approved store APIs/tests. Future verified decision capture is separate work. |
| L6 | Partial-experience follow-ups are derived only from validated unfinished step state, using factual status text and priority sentinel `unspecified`; no due date, owner, recommendation, UI/CLI client, or create IPC | **Accepted/documented limitation** / **Unnecessary for M1b** | Stage 3/4 contract explicitly defines only this verified derivation; D-022 excludes experience-create and follow-up-create IPC. No invented data. UI/CLI is outside the approved M1b Stage 4 surface. |
| L7 | No retrievable prior summary/text version inside immutable schema v2; correction retains only content-free old/new hashes, changed field names, and operation metadata | **Accepted/documented limitation** | D-022 explicitly chooses in-place schema-v2-compatible correction; future retrievable history would require owner-approved schema migration. |
| L8 | `expired` follow-up state is system-owned and not IPC-settable; time-based expiry and completed/dismissed retention cleanup are not implemented | **Deferred to another milestone** | Retention automation/follow-up purge is future M5/owner-confirmable retention work; Stage 4 correctly rejects client attempts to set `expired` and terminal reopening. |
| L9 | Deleted task IDs are intentionally not reusable | **Accepted/documented limitation** | Preserves identity/audit uniqueness with a scrubbed tombstone row; tested by `DeletedTaskIdentityCannotBeRecreatedAndDeletedContentIsScrubbed`. Intentional safety behavior. |
| L10 | Continuation tokens/cursors are valid only for the store/runtime instance that issued them; restart/key rotation invalidates outstanding pages | **Accepted/documented limitation** | Intentional security property of random memory-only HMAC key; clients restart paging from the first page. No cross-restart cursor continuity is claimed by the approved contract. |
| L11 | Heavy prolonged multi-process SQLite contention/soak stress is not separately tested; target concurrency/race/rollback tests exist | **Accepted/documented limitation** | Verification breadth limitation disclosed in Stage 2/3/4 reports. Existing transaction tests cover one-winner correction/update, delete/update serialization, rollback, and FK integrity; no functional defect observed. |
| L12 | Conflict audit event names (`experience.delete_conflict`, `experience.correct_conflict`, `followup.update_conflict`) and unknown-entity list semantics are implementation-defined/implementation-specific | **Accepted/documented limitation** | Permitted by Stage 4 spec; documented in Stage 4 report and covered by tests. |
| L13 | Credential screening remains pattern-based; no independent penetration test or full DLP guarantee | **Accepted/documented limitation** | Existing approved validation/screening tests pass with no content leakage. No M1b spec requirement for independent penetration testing; record as security assurance scope limit. |
| L14 | M1c/M2/M3/M4/M5/M6 behaviors (artifact registry/operations, retrieval/embeddings/context assembly, public continuity/recovery, approvals/grants, proactive engine, real capabilities, production model acceptance, live DB migration) are absent | **Deferred to another milestone** | Fixed milestone order under D-020 and Phase 4 section 16; explicitly outside M1b. Not gaps. |
| L15 | Two pre-existing opt-in tests are skipped: `LiveModelPlanningIsOptIn` and `RealPhase3DatabaseCopyAcceptance` | **Unnecessary for approved M1b scope** | Neither is an M1b requirement; live model is unapproved and M0 real-copy acceptance already separately evidenced. They remain intentionally opt-in. |
| L16 | No experience-create/follow-up-create IPC, and no direct UI/CLI experience client | **Unnecessary for approved M1b scope** | Approved D-022 operation list is exactly six control/read operations. Creation is runtime-owned terminal-task integration or internal/fixture persistence API. Do not add speculative IPC under M1b. |
| L17 | Status documents checked into the repo still state Stage 4 owner acceptance is pending / M1b is in progress, and no acceptance transcript was found in the repo | **Documentation synchronization action (not a functional blocker)** | Owner-reported manual acceptance exists per section G, but checked-in docs were not updated because this audit is read-only. Update status/report/runbook under a separately authorized documentation task before external closure announcement. |

**Blocker count: 0.**

## G. Owner manual acceptance evidence (owner-reported)

The owner reports completing the Stage 4 manual black-box acceptance on disposable SQLite only, executing the procedure in `docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md`.

Owner-reported result: **23/23 assertions passed**, including all `followup-update` cases. Reported coverage included:

- v1/v2 health, protocol negotiation, and experience feature gating;
- terminal-task experience creation with valid identity/summary fields;
- all seven `experience-get` sections and their section isolation;
- `experience-correct` concurrency/optimistic check and configured-scope denial;
- `experience-delete` idempotency, tombstone/operation-ID conflict behavior, and propagation semantics;
- disabled-mode behavior;
- `followup-list` and all `followup-update` transitions/checks, including `open -> accepted -> completed`, server-assigned `decidedBy="owner"`, version changes and idempotent replay, and rejection of stale/expired/terminal/reopen attempts;
- cleanup: runtime stopped, environment restored, disposable temp directory deleted.

Evidence classification: **owner-reported historical acceptance, not freshly executed or independently witnessed by this audit**. No manual test transcript, terminal log, or signed acceptance record was found in the repository. The automated evidence in section C was freshly observed by the auditor separately and remains green. Repository documentation should be updated to record the owner's acceptance date/result and preserve the distinction between owner-reported evidence and automated evidence.

## H. Documentation reconciliation and closeout actions

Non-blocking findings:

1. `DEVELOPMENT_STATUS.md` currently says Stage 4 owner manual acceptance has not been performed, M1b is in progress, and M1b is not marked complete. The Stage 4 implementation report header/status, item in its acceptance matrix, and Stage 4 runbook preconditions carry the same pre-acceptance wording. These must be synchronized with the owner-reported 23/23 result (labelled owner-reported) before an external completion announcement.
2. No owner acceptance artifact (transcript/log) is stored in the repo. If auditability requires it, store a content-free acceptance record or owner note; never include secrets, raw database content, or personal data.
3. Historical Stage 2/3 texts that describe later stages as not yet implemented are stage snapshots and should not be rewritten as if they were present earlier; only status/closeout documents need current-state synchronization.
4. Existing `DEVELOPMENT_STATUS.md` limitations already list the main residual limitations accurately (except for the stale pending-acceptance status). No source/test/schema/roadmap/decision edit is required for M1b closure by this audit.

## I. Blockers and recommendations

**Blockers:** None identified for Phase 4 M1b implementation, automated verification, security/privacy boundaries, or the approved scope.

Recommendations (all non-blocking for M1b capability, some needed for clean phase-closure hygiene):

1. Under a separately authorized documentation change, update `DEVELOPMENT_STATUS.md`, `PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md`, and `PHASE_4_M1B_STAGE_4_RUNBOOK.md` to record the owner-reported 23/23 manual acceptance accurately and mark M1b complete only after the owner confirms the closeout record. Do not retroactively rewrite historical stage sections.
2. Have the owner explicitly record acknowledgment of residual limitations L1 (no pre-enablement backfill), L2 (narrow best-effort pending-marker crash window), L4 (1,000-task reconciliation batch), L5/L6 (empty decisions and limited validated partial follow-ups), L7 (no retrievable prior summary version), and L10 (restart-invalidated cursors) with phase acceptance.
3. Keep the M1b IPC surface at the approved six operations. Any experience-create/follow-up-create IPC, retrievable historical summaries, full DLP scanning, or persistence schema change should require a new owner-approved specification/amendment, not be added under closeout.
4. For future hardening milestones (outside M1b), consider optional prolonged multi-process SQLite contention/soak tests and an independent security review/penetration test; do not represent these as completed M1b evidence.
5. Do not access the live RIO database or backups during documentation sync or future closeout; preserve disposable-only evidence and existing opt-in test boundaries.

## J. Exact source/test file list for independent-review ZIP

Focused M1b evidence bundle (source review list; not a standalone build tree - test execution requires the repository checkout). Paths are relative to `D:\RIO`.

```text
src/Rio.Experience/Rio.Experience.csproj
src/Rio.Experience/ExperienceTypes.cs
src/Rio.Experience/ExperienceExceptions.cs
src/Rio.Experience/ExperiencePages.cs
src/Rio.Experience/ExperiencePolicy.cs
src/Rio.Experience/IExperienceStore.cs
src/Rio.Experience/IExperienceLifecycleJournal.cs
src/Rio.Contracts/ExperienceContracts.cs
src/Rio.Contracts/Protocol.cs
src/Rio.Core/TaskRepository.cs
src/Rio.Core/TaskState.cs
src/Rio.Persistence/Rio.Persistence.csproj
src/Rio.Persistence/SchemaV2.cs
src/Rio.Persistence/SqliteExperienceStore.cs
src/Rio.Persistence/SqliteExperienceLifecycleJournal.cs
src/Rio.Persistence/ContinuationTokenProtector.cs
src/Rio.Persistence/SqliteTaskRepository.cs
src/Rio.Runtime/Rio.Runtime.csproj
src/Rio.Runtime/Program.cs
src/Rio.Runtime/appsettings.json
src/Rio.Runtime/ExperienceRuntime.cs
src/Rio.Runtime/ExperienceServiceCollectionExtensions.cs
src/Rio.Runtime/RuntimeServices.cs
src/Rio.Runtime/AgentRuntime.cs
tests/Rio.Experience.Tests/Rio.Experience.Tests.csproj
tests/Rio.Experience.Tests/ExperiencePolicyTests.cs
tests/Rio.Experience.Tests/ExperienceStage4PolicyTests.cs
tests/Rio.Persistence.Tests/Rio.Persistence.Tests.csproj
tests/Rio.Persistence.Tests/ExperienceStoreTests.cs
tests/Rio.Persistence.Tests/ExperienceStage4StoreTests.cs
tests/Rio.Runtime.IntegrationTests/ExperienceRuntimeIntegrationTests.cs
tests/Rio.Runtime.IntegrationTests/ExperienceStage4IpcTests.cs
tests/Rio.Runtime.IntegrationTests/RuntimeRequestHandlerTests.cs
tests/Rio.Runtime.IntegrationTests/MemoryIpcTests.cs
tests/Rio.Runtime.IntegrationTests/NamedPipeServerTests.cs
tests/Rio.Runtime.IntegrationTests/PipeFrameTests.cs
tests/Rio.Runtime.IntegrationTests/TaskWorkerCancellationTests.cs
tests/Rio.Runtime.IntegrationTests/RuntimeProcessRecoveryTests.cs
```

Supporting documentation to include in the same evidence ZIP if a reviewer needs contract traceability:

```text
docs/architecture/PHASE_4_SPECIFICATION.md
docs/architecture/PHASE_4_M1B_STAGE_4_SPECIFICATION.md
docs/DECISIONS.md
docs/DEVELOPMENT_STATUS.md
docs/PHASE_4_M1B_STAGE_2_IMPLEMENTATION_REPORT.md
docs/PHASE_4_M1B_STAGE_3_IMPLEMENTATION_REPORT.md
docs/PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md
docs/operations/PHASE_4_M1B_STAGE_2_RUNBOOK.md
docs/operations/PHASE_4_M1B_STAGE_3_RUNBOOK.md
docs/operations/PHASE_4_M1B_STAGE_4_RUNBOOK.md
docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md
```

## K. Audit conclusion

Phase 4 M1b is legitimately complete for the approved experience-history foundation: all 16 audited requirement areas pass; the fresh solution restore/build/test run is green (416 passed, 0 failed, 2 known opt-in skips); build has zero warnings/errors; no M1b schema, migration, package, live-database, or system change was found; and known limitations are accepted/documented, deferred to later milestones, or unnecessary for M1b. The only open closeout hygiene item is synchronizing the stale status/report/runbook text with the owner-reported 23/23 manual acceptance and retaining the proper owner-reported evidence label.
