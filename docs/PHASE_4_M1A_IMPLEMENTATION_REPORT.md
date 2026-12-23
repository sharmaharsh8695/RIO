# RIO - Phase 4 M1a Implementation Report

Date: 2026-12-13
Milestone: Phase 4 M1a - durable memory persistence and IPC v2 memory operations
Status: Implemented and automated-tested. M1b has not started.

## A. Summary

M1a adds durable memory on the immutable Phase 4 schema v2 without a new migration:

- A new `Rio.Memory` domain project with explicit memory enums, records, the `IMemoryStore` port, deterministic policy/validation and typed exceptions.
- `SqliteMemoryStore` in `Rio.Persistence` implementing scopes, add/dedup/evidence, get/list, versioned corrections, promotion/confirmation, conflicts, links, entities, soft/hard deletion, tombstones and bounded export.
- Protocol v2 with six additive memory operations and deterministic v1/v2 negotiation. Memory is opt-in (`Memory:Enabled=false` by default) and is not advertised or accepted when disabled.
- Focused persistence and runtime IPC tests, plus documentation.

No automatic extraction, background observation, model-driven promotion, embeddings, retrieval ranking/context assembly, experience generation, artifact work, approvals, proactive events, Windows automation, live database access or live migration was added. No schema change or new dependency was made.

## B. Files changed

Created:

- `src/Rio.Memory/Rio.Memory.csproj` - domain project referencing `Rio.Core`.
- `src/Rio.Memory/MemoryTypes.cs` - enums, records, drafts, queries, export and options types.
- `src/Rio.Memory/MemoryExceptions.cs` - typed validation/not-found/conflict/export exceptions.
- `src/Rio.Memory/MemoryPolicy.cs` - deterministic classification, source binding, confidence ceilings, retention, bounds, credential screening and wire-name conversion.
- `src/Rio.Memory/IMemoryStore.cs` - application-owned memory port.
- `src/Rio.Persistence/SqliteMemoryStore.cs` - SQLite implementation over schema v2.
- `src/Rio.Contracts/MemoryContracts.cs` - IPC v2 request/result DTOs.
- `tests/Rio.Persistence.Tests/MemoryStoreTests.cs` - store behavior tests.
- `tests/Rio.Persistence.Tests/MemoryPolicyTests.cs` - policy/wire/retention/credential tests.
- `tests/Rio.Runtime.IntegrationTests/MemoryIpcTests.cs` - IPC v2, v1 compatibility and disabled-default tests.
- `docs/PHASE_4_M1A_IMPLEMENTATION_REPORT.md` - this report.
- `docs/operations/PHASE_4_M1A_RUNBOOK.md` - operation and verification procedure.

Modified:

- `src/Rio.Contracts/Protocol.cs` - protocol version 2, supported range 1-2, memory operation constants and version-aware operation advertisement.
- `src/Rio.Persistence/Rio.Persistence.csproj` - references `Rio.Memory`.
- `src/Rio.Runtime/RuntimeServices.cs` - memory IPC handlers, typed error mapping and version echo in responses.
- `src/Rio.Runtime/Program.cs` - memory configuration/DI and export root resolution.
- `src/Rio.Runtime/Rio.Runtime.csproj` - references `Rio.Memory`.
- `src/Rio.Runtime/appsettings.json` - explicit disabled default and export root.
- `src/Rio.Transport.NamedPipes/PipeProtocol.cs` - deterministic version echo for supported requests and version matching on the client.
- `tests/Rio.Runtime.IntegrationTests/NamedPipeServerTests.cs` - updated protocol negotiation expectations and unsupported version cases.
- `docs/DEVELOPMENT_STATUS.md` - M1a status and evidence.
- `docs/DECISIONS.md` - D-021 M1a implementation decisions.
- `Rio.sln` - added `src/Rio.Memory/Rio.Memory.csproj`.

## C. Features and requirements

| Requirement | Status |
| --- | --- |
| Durable memory persistence on schema v2 | Implemented and tested |
| Evidence/provenance on every item | Implemented and tested |
| Seven epistemic classes and confidence ceilings | Implemented and tested |
| Model inference never silently becomes confirmed | Implemented and tested (update path rejects class changes; promotion/confirmation requires independent trusted evidence) |
| Intentions and external claims remain distinguishable | Implemented and tested |
| Conflicts surfaced without silent overwrite | Implemented and tested (detection + `unknown_conflicting`; resolution UI is not in M1a) |
| Scopes (user/project/task/session) and strict isolation | Implemented and tested |
| Links, entities and dependent-row handling | Implemented and tested; entity associations are preserved across corrections |
| Retention metadata and expiry | Implemented and tested |
| Create/list/get/update/delete/export | Store-level create plus IPC list/get/update/delete/export; tested |
| Deletion propagation and non-retrievability | Implemented and tested (content scrubbed, evidence/links/entities/conflicts/embeddings/FTS removed, dependents flagged stale) |
| Tombstone/audit semantics without deleted content | Implemented and tested |
| Credential screening for text, evidence references and entity text | Implemented and tested (all evidence insertion paths, add/update/confirm) |
| Caller-supplied metadata validation (SHA-256 hashes, modelRef, policyVersion, entityKind) | Implemented and tested; invalid values rejected before persistence without echoing them |
| IPC v2 operations only as specified | Implemented and tested |
| v1 behavior preserved | Implemented and tested |
| Deterministic version negotiation | Implemented and tested |
| Request/response validation, fail closed | Implemented and tested |
| Memory disabled by default, no automatic writes | Implemented and tested |

Not implemented in M1a: automatic extraction, background observation, model-driven promotion, embeddings/vector search, retrieval ranking or context assembly, experience generation (M1b), artifact work (M1c), approvals, proactive events, Windows automation, and any live-database operation.

## D. Dependencies

None added. `Rio.Memory` uses existing `Microsoft.NET.Sdk` and project references only. `Microsoft.Data.Sqlite` was already referenced by `Rio.Persistence` and remains centrally versioned.

## E. Environment/system changes

None. No environment variable, PATH, service, driver, registry, firewall, startup, scheduled task, ACL or system setting was changed. No live database was opened or migrated. All tests used temporary, isolated SQLite databases under the OS temp directory.

## F. Tests

Commands executed from `D:\RIO`:

1. `dotnet build Rio.sln -v minimal --nologo`
   - Result: Build succeeded. 0 Warning(s), 0 Error(s).
2. `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --nologo --filter "FullyQualifiedName~Memory"`
   - Result: 87 passed, 0 failed, 0 skipped.
3. `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --nologo --filter "FullyQualifiedName~MemoryIpc|FullyQualifiedName~NamedPipeServerTests"`
   - Result: 15 passed, 0 failed, 0 skipped.
4. `dotnet test Rio.sln --no-build --nologo`
   - Result: 274 passed, 2 skipped, 0 failed.
   - Core: 16 passed.
   - Agent: 68 passed.
   - Persistence: 125 passed.
   - Runtime integration: 65 passed, 2 skipped.
   - Skipped: the pre-existing opt-in Layer 2 live-model placeholder and the opt-in §11.8 real-database acceptance harness.

Coverage includes: explicit scope requirement, provenance and evidence, confidence ceilings, model-candidate non-promotion, owner confirmation, evidence independence, duplicate merge, versioning/supersession, stale-token conflict, correction without content change, conflict detection, intention/external-claim separation, scope isolation, retention/expiry, soft-deletion scrub and dependent removal, hard deletion, tombstone idempotency and operation-id conflict, export content/no-overwrite/path validation, credential rejection in content, evidence references (add/add-evidence/confirm), model references, policy version and entity names/kinds/aliases, SHA-256 format validation for source and evidence fragment hashes, entity-association preservation across corrections and confirmation, correction rollback, invalid source bindings, strict wire names, deterministic pagination/filtering, v1 health/submit/get compatibility, v2 negotiation, memory-disabled behavior, strict payload validation and typed errors.

## G. Errors and fixes

1. Initial build failed with ambiguous type names between `Rio.Contracts.MemoryExportRequest/MemoryExportResult/MemoryDeleteResult` and the domain types.
   - Root cause: both namespaces were imported in `SqliteMemoryStore` and `RuntimeServices`.
   - Fix: renamed the IPC DTOs to `MemoryExportIpcRequest`, `MemoryExportIpcResult` and `MemoryDeleteIpcResult`, and used the domain type explicitly for the store call.
2. Build failed with CA1416 for `PerUserAclVerifier.VerifyDirectory` because it is Windows-only.
   - Fix: guard the export ACL verification with `OperatingSystem.IsWindows()`; runtime itself is already Windows-only.
3. Tests failed with SQLite `FOREIGN KEY constraint failed` in `InsertAuditAsync`.
   - Root cause: memory identifiers were passed as `AuditEvents.task_id`, which references `Tasks(task_id)`.
   - Fix: memory audit events now use `task_id = NULL`; event identity remains in `event_type`/`event_key`/`details_json`.
4. Store/policy review found two semantic gaps: `memory-update` could change the epistemic class, and edit object JSON was size-checked as a reference.
   - Fix: corrections now reject class changes (promotion must use `memory-confirm` with evidence), and edit object JSON is validated with the object-size rule.
5. Repeated-delete tests exposed no separate memory tombstone table.
   - Fix: the v2 `AuditEvents.event_key` unique index is used as the tombstone identity (`memory.delete:{operationId}`), consistent with the locked schema.
6. Independent review found evidence `SourceRef` was length-checked but not credential-screened, so a secret could enter `MemoryEvidence` through initial draft evidence, `AddEvidenceAsync` or the reference supplied to `ConfirmAsync`.
   - Fix: `MemoryPolicy.ValidateEvidenceDraft` now screens `SourceRef`; `ValidateDraft` validates embedded evidence drafts up front; `InsertEvidenceAsync` screens every row immediately before persistence (covering internally generated and copied evidence); entity canonical names and aliases are screened in `EnsureEntityAsync`. The existing exception text does not echo the rejected value.
7. Independent review found `UpdateAsync` created a replacement version and `supersedes` link but did not carry over the old row's entity associations.
   - Fix: correction copies same-scope `MemoryItemEntities` rows to the new version inside the existing transaction. The superseded row keeps its historical associations, and a failed correction rolls back the replacement and its copied associations.
8. Final source review found remaining metadata validation gaps: `MemoryDraft.SourceHash` was persisted without validation, `MemoryDraft.ModelRef` was only length-validated, `MemoryEvidenceDraft.FragmentHash` was only length-validated (≤128), and `EnsureEntityAsync.entityKind` was only length-validated.
   - Fix: `MemoryPolicy.ValidateHash` requires exactly 64 hexadecimal characters for non-null `SourceHash` and `FragmentHash` (the SHA-256 convention of `MemoryPolicy.Hash`); `InsertEvidenceAsync` re-validates `fragmentHash` on every evidence insertion path; `ModelRef`, `PolicyVersion` and entity kinds are credential-screened alongside the existing text fields. All validation runs before database writes, existing generic exception messages are retained, and rejected values are never echoed.
   - Test fixture cleanup: three existing promotion/correction tests supplied placeholder evidence hashes (`"model-fragment"`, `"user-fragment"`, `"user-fragment-2"`); they now use `MemoryPolicy.Hash(...)` digests so they represent valid inputs.

No unresolved test failure remains.

## H. Deviations

1. No `memory-create` IPC operation exists in the Phase 4 specification's operation table, although M1a requires create/read/update/delete. Creation is implemented at the application-owned store boundary (`IMemoryStore.AddAsync`) and is not exposed as an IPC operation. A future approved milestone/UI or an owner-approved protocol addition must define the user-facing creation entry point.
2. The immutable v2 `MemoryItems` table has no version/concurrency column. `content_hash` (SHA-256) is used as the deterministic optimistic-concurrency token for `memory-update`; a correction that does not change content is rejected. This is documented on `MemoryItem.Version` and in D-021.
3. The specification mentions score reasons for retrieval but schema v2 has no score-reason storage. No retrieval/ranking is implemented in M1a; the store's list supports only deterministic substring filtering.
4. The Phase 4 schema has no memory tombstone table. Deletion idempotency uses `AuditEvents.event_key` with a content-free `details_json` payload, matching the existing v2 audit design.
5. `Protocol.Version` is now 2 while `MinSupportedVersion=1`. Responses echo a supported request version; an unsupported request receives the runtime's current version. This preserves v1 callers and satisfies deterministic negotiation.
6. Soft deletion flags dependent `derived_from` records as `derived_stale` rather than rewriting them. M1a creates no derived memory records; strict content propagation for generated experience/context data belongs to later milestones.

## I. Security and privacy review

- All memory content is screened by the existing `CredentialInputDetector` before persistence and before correction; evidence `SourceRef` values are screened on every insertion path (initial draft evidence, `AddEvidenceAsync`, `ConfirmAsync`'s reference, internally generated and copied evidence), and entity canonical names, entity kinds and aliases are screened in `EnsureEntityAsync`. `ModelRef` and `PolicyVersion` are screened on draft validation. Rejected values are never echoed in errors, IPC responses or logs.
- Caller-supplied hashes are strictly validated: non-null `MemoryDraft.SourceHash` and `MemoryEvidenceDraft.FragmentHash` must be exactly 64 hexadecimal characters (SHA-256, matching `MemoryPolicy.Hash`), including on the evidence-copy path; arbitrary text is never stored as a hash.
- Audit rows never contain memory content, evidence text, deleted content or export file contents. They contain identifiers, hashes, classes, modes and reason codes only.
- Evidence stores only a fragment hash, reference, trust, timing and independence flag; never the raw fragment.
- Every operation requires an explicit existing scope. There is no global/wildcard query and no cross-scope update path.
- Soft delete scrubs content, subject, predicate, object JSON, source reference and model reference, and removes evidence, links, entity joins, conflicts, embeddings and FTS/SearchTerms rows. Hard delete removes the row and cascades.
- Export is confined to the configured owner-approved root, validates a JSON-only file name, rejects `..`/rooted paths, uses `CreateNew` (no overwrite) and is bounded by `Memory:MaxExportItems`; it writes only a content-free audit event.
- IPC payloads are exact-field validated; unknown/duplicate fields, invalid enum wire names, stale versions and out-of-range limits fail closed.
- No secrets, tokens, personal files, live database or system settings were accessed. No dependency was added.
- Not fully verified: arbitrary-secret detection is still pattern-based, ACL behavior was exercised only on the owner's Windows account, and no cross-account memory-export denial test was run.

## J. Manual black-box testing

Automated integration tests exercise the named-pipe request handler and store; no UI exists for memory. Owner-verifiable steps using only disposable data:

1. Build and run the focused memory tests:
   - `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --filter "FullyQualifiedName~Memory"`
   - `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --filter "FullyQualifiedName~MemoryIpc"`
   - Expected: all pass; no file under `%LOCALAPPDATA%\RIO\state.db` is touched.
2. Default startup check:
   - Start the runtime with the default `appsettings.json`.
   - Send `health` at protocol v2. Expected: `supportedOperations` contains only `health`, `submit-text`, `get-task`, `cancel-task`.
   - Send `memory-list`. Expected: `feature_disabled`.
3. Opt-in advertisement check (disposable database only):
   - Set `Memory:Enabled=true` in a local test configuration and point the runtime at a disposable database path.
   - Send `health` at protocol v2. Expected: six `memory-*` operations are advertised.
   - Send the same `health` at protocol v1. Expected: protocol version 1 and only the four v1 operations.
4. Deletion/export behavior is covered by `MemoryStoreTests`; an owner can inspect the temp database/export artifacts only while the test is paused, because the tests delete their temp directory on completion.

Actual result: automated checks passed; manual steps 1-3 were not independently re-executed by the coding agent beyond the automated integration tests.

## K. Remaining work and risks

- M1b (experience generation) is not started. No experience rows or decisions are generated.
- M1c artifact work is not started.
- No IPC operation creates memory; creation is store-level only (see deviation 1).
- No automatic extraction, background observation or model-driven writes.
- Conflict detection is limited to trusted active records sharing subject/predicate with overlapping validity. Conflict resolution is not exposed through IPC.
- Entity management has no IPC surface; `EnsureEntityAsync` is application-internal and used by draft entity references.
- Soft-delete dependent handling relies on `derived_stale` because no derived memory/experience data exists yet.
- Retrieval/ranking, embeddings and context assembly remain M2 and are not claimed.
- Audit and tombstone retention/purge automation remains a later owner decision.
- Arbitrary-secret detection remains best-effort; ACL and cross-account behavior were not re-tested.

## L. Final acceptance matrix

| Acceptance criterion | Result | Evidence |
| --- | --- | --- |
| Schema v2 used unchanged; no migration edit | Pass | `SchemaV2.Version=2` unchanged; no new migration; store queries v2 tables |
| Memory created only through trusted application code | Pass | `IMemoryStore.AddAsync`; no automatic extraction path |
| Epistemic classes preserved | Pass | `MemoryPolicyTests`, `MemoryStoreTests` |
| Model inference cannot self-promote | Pass | Candidate/confirmation test; update rejects class change |
| Intentions/external claims distinguishable | Pass | `IntentionsAndExternalClaimsStayDistinctFromConfirmedFacts` |
| Conflicts not silently overwritten | Pass | `ConflictingActiveFactsAreSurfacedAndNotSilentlyOverwritten` |
| Explicit scopes and isolation | Pass | `ScopesAreStrictlyIsolated`, `AddRequiresAnExplicitExistingScope...` |
| Evidence/provenance persisted | Pass | `AddPersists...WithoutContentInAudit`, evidence tests |
| Credential-like evidence references rejected on every path | Pass | `CredentialLikeEvidenceReferenceIsRejectedOnAdd...`, `...ByAddEvidence...`, `...ByConfirm...` |
| Credential-like entity names/aliases rejected | Pass | `CredentialLikeEntityNameOrAliasIsRejectedAndNotPersisted` |
| Invalid source hashes rejected | Pass | `InvalidSourceHashIsRejectedAndNotPersisted`, `HashesMustBeSha256HexDigests` |
| Invalid evidence fragment hashes rejected | Pass | `InvalidEvidenceFragmentHashIsRejectedAndNotPersisted`, `InvalidEmbeddedEvidenceFragmentHash...` |
| Credential-like model references rejected | Pass | `CredentialLikeModelReferenceIsRejectedAndNotPersisted` |
| Credential-like entity kinds rejected | Pass | `CredentialLikeEntityKindIsRejectedAndNotPersisted` |
| Credential-like policy versions rejected | Pass | `CredentialLikePolicyVersionIsRejectedAndNotPersisted` |
| Valid hashes/model refs/entity kinds still accepted | Pass | `ValidSha256HashesModelReferenceAndEntityKindAreAccepted`, `UppercaseHexadecimalHashesAreAccepted`, existing model/entity tests |
| Entity associations preserved across corrections | Pass | `CorrectionPreservesASingleEntityAssociation...`, `CorrectionAndConfirmationPreserveMultiple...`, `FailedCorrectionRollsBack...` |
| Retention/expiry metadata | Pass | `RetentionExpiryIsStoredAndAppliedOnReadAndList` |
| CRUD/update/confirm/export | Pass | Store tests and `MemoryIpcTests` |
| Deletion propagation and non-retrievability | Pass | Soft/hard deletion tests; dependent-row counts |
| Tombstone/audit without content | Pass | Audit assertions in create/delete/export tests |
| IPC v2 memory operations exactly as specified | Pass | `Protocol.MemoryOperations`, `MemoryIpcTests` |
| v1 behavior preserved | Pass | `V1RequestsKeepV1Behaviour...`, `NamedPipeServerTests` |
| Deterministic version negotiation | Pass | Version echo/negotiation tests |
| Strict request/response validation | Pass | `MemoryPayloadsAreValidatedStrictly`, exact-field parser |
| Memory disabled by default | Pass | `MemoryDisabledByDefault...`, `appsettings.json` |
| No excluded milestone implemented | Pass | No embeddings/retrieval/experience/artifact/approval/proactive code; no new package |
| Build clean | Pass | 0 warnings, 0 errors |
| Full automated suite | Pass | 274 passed, 2 pre-existing opt-in skips |

## M. Post-review corrections (2026-12-15)

Independent review requested two targeted hardening corrections. No schema, migration, dependency, IPC operation or milestone scope changed.

### M.1 Credential screening for evidence references and entity text

Root cause: `MemoryPolicy.ValidateEvidenceDraft` enforced length/bounds on `SourceRef` but did not invoke `CredentialInputDetector`, so credential-like text could be persisted as evidence through draft evidence on `AddAsync`, `AddEvidenceAsync`, and the reference supplied to `ConfirmAsync`. Entity canonical names and aliases had the same accidental-storage property.

Fix:
- `MemoryPolicy.ValidateEvidenceDraft` screens `SourceRef` with the existing `EnsureNoCredentialLikeContent` guard.
- `MemoryPolicy.ValidateDraft` validates every embedded evidence draft before any database work.
- `SqliteMemoryStore.InsertEvidenceAsync` screens every row immediately before persistence, covering internally generated evidence and evidence copied during correction.
- `SqliteMemoryStore.EnsureEntityAsync` screens canonical names and aliases.
- Rejections use the existing generic message and never echo the rejected value.

New tests (all passing):
- `CredentialLikeEvidenceReferenceIsRejectedOnAddAndNothingIsPersisted`
- `CredentialLikeEvidenceReferenceIsRejectedByAddEvidenceAndNotPersisted`
- `CredentialLikeEvidenceReferenceIsRejectedByConfirmAndNotPersisted`
- `CredentialLikeEntityNameOrAliasIsRejectedAndNotPersisted`

### M.2 Entity associations preserved when correcting a memory

Root cause: `UpdateAsync` inserted the replacement row, superseded the old row and created the `supersedes` link, but did not copy the old row's `MemoryItemEntities` rows.

Fix: within the existing correction transaction, `UpdateAsync` now copies `MemoryItemEntities` rows from the superseded version to the new version, joined to `MemoryEntities` so only same-scope entities are eligible. Historical associations on the superseded row are left untouched. A failure later in the transaction (including the evidence ceiling) rolls back the replacement, its evidence and its copied associations.

New tests (all passing):
- `CorrectionPreservesASingleEntityAssociationOnTheNewVersion`
- `CorrectionAndConfirmationPreserveMultipleEntityAssociations` (corrects, then confirms, and checks both versions)
- `FailedCorrectionRollsBackAndPreservesOriginalAssociations` (forces a mid-transaction failure and verifies the original item, associations and evidence are unchanged)

### M.3 Verification after corrections

1. `dotnet build Rio.sln -v minimal --nologo` - Build succeeded, 0 warnings, 0 errors.
2. `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --nologo --filter "FullyQualifiedName~Memory"` - 62 passed, 0 failed, 0 skipped.
3. `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --nologo --filter "FullyQualifiedName~MemoryIpc|FullyQualifiedName~NamedPipeServerTests"` - 15 passed, 0 failed, 0 skipped.
4. `dotnet test Rio.sln --no-build --nologo` - 249 passed, 2 skipped, 0 failed.
5. `git diff --check` - exit 0; only LF/CRLF informational warnings.

No live database, M0 acceptance backup, schema, migration, dependency or system setting was read or changed; all tests used disposable temp databases.

## N. Final metadata validation hardening (2026-12-18)

Source review confirmed the prior two corrections and identified remaining caller-supplied metadata validation gaps. No schema, migration, dependency, IPC operation or milestone scope changed.

### N.1 Findings, root causes and fixes

1. `MemoryDraft.SourceHash` was persisted without validation.
   - Root cause: `ValidateDraft` never inspected `SourceHash`.
   - Fix: `MemoryPolicy.ValidateHash` now requires non-null `SourceHash` to be exactly 64 hexadecimal characters (SHA-256, matching `MemoryPolicy.Hash`), before any database write. A null value keeps the existing behaviour where the store derives the digest from the content hash.
2. `MemoryEvidenceDraft.FragmentHash` was only length-checked (≤128).
   - Root cause: `ValidateEvidenceDraft` accepted arbitrary text up to 128 characters.
   - Fix: non-null `FragmentHash` now uses the same 64-hex-character SHA-256 rule; null keeps the application-derived `MemoryPolicy.Hash(...)` default. `InsertEvidenceAsync` also re-validates `fragmentHash` immediately before persistence, covering internally generated and copied evidence.
3. `MemoryDraft.ModelRef` was length-validated but not credential-screened.
   - Fix: `ValidateDraft` screens `ModelRef` through the existing `CredentialInputDetector` guard.
4. `EnsureEntityAsync.entityKind` was length-validated but not credential-screened.
   - Fix: `EnsureEntityAsync` screens `entityKind` in the same guard as canonical names and aliases.
5. Adjacent field review: `MemoryDraft.PolicyVersion` was caller-supplied free text up to 64 bytes that was persisted without credential screening.
   - Fix: `ValidateDraft` screens `PolicyVersion` as well. Enum fields, ranged integers, timestamps, generated/opaque IDs, application-generated content hashes (`content_hash`) and `EntityIds` remain under their existing constraints; no broader validation was added.

Rejected values are never echoed: hash failures use the field name only, and credential screening uses the existing generic message.

### N.2 Test fixture correction

Three pre-existing tests (`PromotionRequiresIndependentTrustedEvidenceAndAValidTarget`, `VerifiedTaskOutcomeCannotBeCreatedByOwnerConfirmationOrUserEvidence`) used non-hash placeholder strings as `FragmentHash`. They now pass `MemoryPolicy.Hash("model-fragment")`, `MemoryPolicy.Hash("user-fragment")` and `MemoryPolicy.Hash("user-fragment-2")` so they represent valid SHA-256 input.

### N.3 New tests (all passing)

Persistence store tests:
- `InvalidSourceHashIsRejectedAndNotPersisted` (theory: non-hash text, empty, 63 chars, 65 chars, non-hex character, credential-like text; asserts generic message and zero stored items/evidence)
- `InvalidEvidenceFragmentHashIsRejectedAndNotPersisted` (theory via `AddEvidenceAsync`; asserts generic message and unchanged evidence count)
- `InvalidEmbeddedEvidenceFragmentHashIsRejectedOnAddAndNothingIsPersisted`
- `CredentialLikeModelReferenceIsRejectedAndNotPersisted`
- `CredentialLikeEntityKindIsRejectedAndNotPersisted`
- `CredentialLikePolicyVersionIsRejectedAndNotPersisted`
- `ValidSha256HashesModelReferenceAndEntityKindAreAccepted` (valid `SourceHash`, evidence `FragmentHash`, model ref, entity kind and association all stored)
- `UppercaseHexadecimalHashesAreAccepted`

Policy unit tests:
- `HashesMustBeSha256HexDigests` (theory covering null, lowercase, mixed-case, empty, short, 63/65 chars and non-hex)

Existing model-reference and entity-kind tests continue to pass unchanged.

### N.4 Verification (final tree)

1. `dotnet build Rio.sln -v minimal --nologo` - Build succeeded, 0 warnings, 0 errors.
2. `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --nologo --filter "FullyQualifiedName~Memory"` - 87 passed, 0 failed, 0 skipped.
3. `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --nologo --filter "FullyQualifiedName~MemoryIpc|FullyQualifiedName~NamedPipeServerTests"` - 15 passed, 0 failed, 0 skipped.
4. `dotnet test Rio.sln --no-build --nologo` - 274 passed, 2 skipped, 0 failed (Core 16, Agent 68, Persistence 125, Runtime integration 65 + 2 pre-existing opt-in skips).
5. `git diff --check` - exit 0; only LF/CRLF informational warnings.

No live database, M0 acceptance backup, schema, migration, dependency or system setting was read or changed; all tests used disposable temp databases.
