# RIO - Phase 4 M1b Stage 4 Experience and Follow-up IPC Runbook

Status: Stage 4 implemented and automated-tested 2026-12-21; continuation-token authentication correction completed and automated-tested 2026-12-23; M1b closeout recorded 2026-12-23. Independent source review found no blocking defects. Owner manual acceptance is owner-reported evidence: 23/23 `followup-update` assertions passed, including all `followup-update` cases; it was not independently re-executed by the coding agent. Phase 4 M1b is accepted and complete for its approved scope. Applies to immutable schema v2 only. Related documents: `docs/architecture/PHASE_4_M1B_STAGE_4_SPECIFICATION.md`, `docs/DECISIONS.md` (D-022), `docs/PHASE_4_M1B_STAGE_4_IMPLEMENTATION_REPORT.md`, `docs/DEVELOPMENT_STATUS.md`, `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`.

## 1. Scope

Stage 4 adds six additive IPC v2 operations for local owner control over existing experience history:

- `experience-list` - bounded, filtered, scope-bound, paginated experience summaries.
- `experience-get` - one in-scope non-deleted experience through one exact section (`overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`) with bounded child pagination.
- `experience-delete` - existing idempotent deletion with tombstone/audit and deletion propagation.
- `followup-list` - bounded, filtered, scope-bound paginated follow-up views.
- `followup-update` - explicit edit and state transition with optimistic concurrency and runtime-assigned `decidedBy`.
- `experience-correct` - in-place summary correction changing only the three summaries and derived content hash, with content-hash optimistic concurrency and content-free audit.

Not in Stage 4: experience/follow-up creation IPC, UI/CLI client, schema v2 changes/migrations, new packages, retrieval/context assembly, artifact operations, approvals, proactive events, Windows automation, M2-M6 work, and access to the owner's live database.

## 2. Safety rules

- Never point tests, verification or this runbook at the owner's real RIO database or backups (`%LOCALAPPDATA%\RIO\...`). Use disposable SQLite databases under the OS temp directory only.
- Do not create, modify or migrate schema v2 in any manual check. Stage 4 adds no migration and uses the existing disposable v2 database lifecycle.
- Do not enable `Experience:Enabled=true` against the live database as a verification shortcut.
- Do not treat this runbook as permission to access the live database or to implement M2+ behavior.
- Do not weaken scope checks, exact-field validation, credential screening, byte budgets or content-free audit/logging rules.
- Remove only your own temporary manual-check directory after reviewing the results; never delete the live database or backups.

## 3. Configuration and protocol behavior

Defaults in `src/Rio.Runtime/appsettings.json`:

```json
"Experience": {
  "Enabled": false,
  "ScopeId": "local-user"
}
```

- `Experience:Enabled` defaults to `false`. Disabled mode advertises no experience/follow-up operations and returns `feature_disabled` (on v2) for them.
- Enabling requires a valid non-empty `Experience:ScopeId`; startup validation rejects enabled empty/control-character scopes with a sanitized error. `local-user` in `appsettings.json` is only an example.
- v1 callers always see only `health`, `submit-text`, `get-task`, `cancel-task`; calling an experience/follow-up operation with `protocolVersion=1` returns `unknown_operation` with version 1 echoed.
- v2 `health` advertises the six experience/follow-up operations only when enabled; the order after the four v1 operations is memory operations (if enabled) then experience operations. Unsupported protocol versions remain `unsupported_protocol`.
- Every experience request requires a valid explicit `scopeId` equal to the configured `Experience:ScopeId`; mismatch returns `scope_denied` before any store access. Unknown/deleted/cross-scope targets return `not_found`.
- All requests are strict exact-field JSON objects. Unknown fields (including actor/role/ownership/authorization overrides), missing required keys, duplicate keys, bad enum spellings/IDs/hashes/tokens/ranges return sanitized `invalid_request`; credential-like summary/text/priority content returns `credential_like_input` without echo.
- Continuation tokens are opaque base64url tokens (maximum 512 characters) authenticated by the store with HMAC-SHA-256 over the token version, family tag, scope/filter or scope/experience/section binding fingerprint, and exact pagination offset; the authentication tag is verified in constant time before any offset is trusted. Tampered, truncated, malformed, cross-scope/filter/experience/section/family, or legacy unauthenticated tokens return sanitized `invalid_request`. The random 32-byte authentication key is held only in memory for the lifetime of the runtime's singleton store instance and is never persisted to SQLite, audit events, logs, or error messages. **Outstanding cursors do not survive a runtime restart or key rotation**; after restart, clients restart paging from the first page and expect old tokens to be rejected as `invalid_request`.

## 4. Verification procedure (disposable data only)

Commands from `D:\RIO`:

1. Restore solution:

   `dotnet restore Rio.sln --nologo`

   Expected: succeeds (projects up to date).

2. Full solution build:

   `dotnet build Rio.sln --no-restore --nologo -v q`

   Expected: build succeeded, 0 warnings, 0 errors.

3. Focused Stage 4 policy tests:

   `dotnet test tests\Rio.Experience.Tests\Rio.Experience.Tests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4PolicyTests"`

   Expected on 2026-12-23: 32 passed, 0 failed, 0 skipped.

4. Focused Stage 4 persistence tests:

   `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4StoreTests"`

   Expected on 2026-12-23: 8 passed, 0 failed, 0 skipped (including authenticated continuation-token adversarial tests for list, child sections and follow-up list).

5. Focused Stage 4 runtime/IPC tests:

   `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --no-build --nologo -v q --filter "FullyQualifiedName~ExperienceStage4IpcTests"`

   Expected on 2026-12-23: 14 passed, 0 failed, 0 skipped (including tampered/cross-binding/restart `invalid_request` token cases).

6. Full solution tests:

   `dotnet test Rio.sln --no-build --nologo -v q`

   Expected on 2026-12-23: 416 passed, 0 failed, 2 skipped. Suites: Core 16 passed; Experience 65 passed; Agent 68 passed; Persistence 152 passed; Runtime integration 115 passed, 2 skipped. Skips are the pre-existing opt-in live-model placeholder and the opt-in section 11.8 real-database acceptance harness; neither is run by this procedure.

7. Whitespace check:

   `git diff --check`

   Expected: exit 0, no whitespace errors in modified/new files (pre-existing CRLF advisories may appear).

All automated Stage 4 tests create disposable v2 databases under the temp directory and remove them on disposal. No manual database setup is needed for automated checks.

## 5. Operation reference and JSON examples

Request envelopes use exact fields `protocolVersion`, `requestId`, `operation`, `payload`, `deadlineUtc` (within the 10-second protocol deadline). Responses echo the negotiated request version and use the existing frame/response limits (65,536-byte request frame, 32,768-byte response envelope).

### `experience-list`

Payload: `{"scopeId":"local-user","outcome":"failed","entityId":"entity-1","createdFromUtc":"2026-12-01T00:00:00Z","createdToUtc":"2026-12-31T23:59:59Z","limit":50,"continuationToken":"..."}` with only `scopeId` required.

- Result: `items: ExperienceSummary[]`, `continuationToken: string|null`.
- Order: `createdUtc DESC, experienceId DESC`. Filters apply before pagination; deleted rows are excluded. Summary omits summaries, decisions, follow-ups, links and counts.
- `limit` default 50/max 200; tokens are HMAC-authenticated and bound to scope and normalized filter fingerprint; tampered, mismatched, malformed or pre-restart tokens return `invalid_request`.
- Pages are sized by the actual serialized envelope against 32,768 UTF-8 bytes. An oversized single item returns sanitized `result_too_large`; never a generic oversized `internal_error`.
- Unknown `entityId` filter returns a successful empty list with null token.

### `experience-get`

Payload: `{"scopeId":"local-user","experienceId":"<id>","section":"summaries","limit":50,"continuationToken":"..."}`.

- `section` is exactly one of `overview`, `objective`, `summaries`, `decisions`, `followups`, `entities`, `artifacts`.
- `limit`/`continuationToken` are accepted only for child sections `decisions`, `followups`, `entities`, `artifacts`; including either key for `overview`, `objective`, or `summaries` returns `invalid_request`.
- Child sections default 50/max 200 and bind HMAC-authenticated tokens to scope + experienceId + section. Tokens are valid only for the issuing runtime/store instance; tampered, truncated, malformed, cross-experience/scope/section/family or post-restart tokens return `invalid_request`. Ordering: decisions `decidedUtc ASC, decisionId ASC`; follow-ups `createdUtc ASC, followUpId ASC`; entities `entityId ASC`; artifacts `artifactId ASC, role ASC`.
- Results contain only the selected section DTO; artifacts expose only link identity and role.

### `experience-delete`

Payload: `{"scopeId":"local-user","experienceId":"<id>","operationId":"owner-delete-1","reasonCode":"user_request"}`.

- Result: `experienceId`, `scopeId`, `taskId`, `outcome`, `tombstoneId` (`experience.delete:<operationId>`), `alreadyDeleted`.
- Same `operationId` + identical parameters replays the prior result with `alreadyDeleted=true` and no duplicate audit; different parameters return `operation_id_conflict` and one idempotent content-free conflict audit. Fresh delete after success or unknown target returns `not_found`.
- Removes owned decisions, follow-ups, entity links and artifact links; preserves artifact and memory rows while marking only matching same-scope derived `task_outcome` memory `source_deleted`; retains a scrubbed `status='deleted'` row so task identity cannot be recreated. Proactive follow-ups survive.

### `followup-list`

Payload: `{"scopeId":"local-user","experienceId":"<id>","state":"open","sourceKind":"experience","limit":50,"continuationToken":"..."}` with only `scopeId` required.

- `state`: `open|suggested|accepted|dismissed|completed|expired`; `sourceKind`: `experience|event|obligation|user`.
- Order: `createdUtc DESC, followUpId DESC`. Returns proactive rows with null `experienceId` when no experience filter is supplied.
- Continuation tokens are HMAC-authenticated and bound to scope, normalized filter fingerprint (including optional experience filter) and pagination offset; tampered, malformed, cross-filter/scope/experience/family or pre-restart tokens return `invalid_request` and do not survive runtime restart.
- An unknown/deleted/out-of-scope `experienceId` filter returns `not_found`.
- Each item includes the server-computed opaque lowercase SHA-256 `version`; byte-budget paging and sanitized `result_too_large` apply as for `experience-list`.

### `followup-update`

Payload (all keys required; `dueUtc` key may be `null` to clear):

```json
{
  "scopeId": "local-user",
  "followUpId": "<followUpId>",
  "operationId": "owner-fu-1",
  "expectedVersion": "<64 lowercase hex SHA-256 version from followup-list/get>",
  "reasonCode": "user_edit",
  "text": "Call the supplier about the failed step.",
  "dueUtc": null,
  "priority": "high",
  "state": "accepted"
}
```

- Allowed state changes: `open -> accepted|dismissed|completed`; `suggested -> accepted|dismissed`; `accepted -> completed|dismissed`. Terminal states (`dismissed`, `completed`, `expired`) cannot be edited or reopened. Same-state edits are allowed only for non-terminal states with at least one editable change among `text`, `dueUtc`, `priority`. No-op updates return `invalid_request` unless they replay the same operation ID. Unlisted transitions and any attempt to set `expired` return `conflict`.
- Immutable by contract: `followUpId`, `experienceId`, `scopeId`, `sourceKind`, `sourceRef`, `createdUtc`, server-managed `updatedUtc`, `version`, `decidedBy`. `decidedBy` is never accepted from clients; transitions to accepted/dismissed/completed assign `"owner"`, while same-state edits preserve the existing value.
- Stale `expectedVersion` returns `conflict`; same operation ID with matching parameters replays the record only if the current state still matches the recorded new version, otherwise `conflict`; same operation ID with different parameters returns `operation_id_conflict` with idempotent content-free conflict audit.
- `text` and `priority` are nonblank and bounded (4,096 and 64 UTF-8 bytes); credential-like input returns `credential_like_input`.

### `experience-correct`

Payload (all keys required; summary keys may be `null` to clear):

```json
{
  "scopeId": "local-user",
  "experienceId": "<experienceId>",
  "operationId": "owner-correct-1",
  "expectedContentHash": "<current 64 lowercase hex contentHash from experience-get>",
  "reasonCode": "user_correction",
  "executionSummary": "Owner-corrected execution summary.",
  "outcomeSummary": null,
  "decisionSummary": null
}
```

- Result: `experienceId`, `taskId`, `scopeId`, `contentHash`, `changedFields` (sorted changed summary field names).
- Only the three summaries and derived `contentHash` change. Objective/objectiveHash, identity/scope/session, timestamps, outcome, importance, sensitivity, retention, status, sourceTrust, policyVersion, `lastVerifiedUtc`, `derivedStale`, and all children are preserved. A correction is not verification.
- No-op correction returns `invalid_request`; stale hash, non-active status, or later-state replay returns `conflict`; deleted/unknown/cross-scope returns `not_found`; credential-like input returns `credential_like_input`.
- Replaying the same operation ID/parameters returns the recorded result while current `contentHash` still equals the recorded new hash; otherwise `conflict`. Different parameters with the same operation ID return `operation_id_conflict` and an idempotent content-free conflict audit.
- Audit keys: `experience.corrected:<operationId>` and `experience.correct_conflict:<operationId>:<fingerprint>`; audit contains IDs, hashes, field names, reason/operation IDs, fingerprint and timestamp only, never summary or objective text.

## 6. Owner manual black-box procedure (disposable database only)

Owner-reported completion evidence: 23/23 `followup-update` assertions passed, including all `followup-update` cases. This is owner-reported evidence and was not independently re-executed or witnessed by the coding agent; the procedure below is retained for reference and repeat verification. See `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`.

Use a new temp directory and a disposable database; never use `%LOCALAPPDATA%\RIO\state.db`.

1. Start the runtime with an isolated disposable database, experience enabled, and no model provider required:

   ```powershell
   $work = Join-Path $env:TEMP ("rio-stage4-" + [Guid]::NewGuid().ToString("N"))
   New-Item -ItemType Directory -Path $work | Out-Null
   $env:RIO_DATABASE_PATH = Join-Path $work "state.db"
   $env:Experience__Enabled = "true"
   $env:Experience__ScopeId = "local-user"
   dotnet run --project src\Rio.Runtime --no-build
   ```

2. In a second PowerShell window, define this small length-prefixed JSON-pipe helper and check `health`:

   ```powershell
   function Invoke-RioPipe {
     param([string]$Operation, [string]$PayloadJson, [int]$ProtocolVersion = 2)
     $deadline = [DateTimeOffset]::UtcNow.AddSeconds(5).ToString("O")
     $requestId = [Guid]::NewGuid().ToString("N")
     $json = '{"protocolVersion":' + $ProtocolVersion + ',"requestId":"' + $requestId +
       '","operation":"' + $Operation + '","payload":' + $PayloadJson +
       ',"deadlineUtc":"' + $deadline + '"}'
     $bytes = [Text.Encoding]::UTF8.GetBytes($json)
     $pipe = [IO.Pipes.NamedPipeClientStream]::new(".", "rio-runtime-v1", [IO.Pipes.PipeDirection]::InOut)
     try {
       $pipe.Connect(5000)
       $prefix = [BitConverter]::GetBytes([uint32]$bytes.Length)
       $pipe.Write($prefix, 0, 4)
       $pipe.Write($bytes, 0, $bytes.Length)
       $pipe.Flush()
       $header = New-Object byte[] 4
       $read = 0
       while ($read -lt 4) {
         $n = $pipe.Read($header, $read, 4 - $read)
         if ($n -eq 0) { throw "truncated response header" }
         $read += $n
       }
       $length = [BitConverter]::ToUInt32($header, 0)
       $response = New-Object byte[] $length
       $read = 0
       while ($read -lt $length) {
         $n = $pipe.Read($response, $read, $length - $read)
         if ($n -eq 0) { throw "truncated response body" }
         $read += $n
       }
       [Text.Encoding]::UTF8.GetString($response)
     } finally {
       $pipe.Dispose()
     }
   }

   Invoke-RioPipe "health" "{}"
   Invoke-RioPipe "health" "{}" 1
   ```

   Expected: v2 health advertises `health`, `submit-text`, `get-task`, `cancel-task` plus the six memory operations only if `Memory:Enabled=true` and the six experience operations (`experience-list`, `experience-get`, `experience-delete`, `followup-list`, `followup-update`, `experience-correct`). v1 health advertises only the four original operations and echoes protocol version 1.

3. Create disposable history through the normal runtime task flow (provider is disabled by default, so a submitted task reaches a terminal failed state and an enabled runtime records one experience). After `submit-text`, wait briefly or poll `get-task` with the returned task ID until it reaches a terminal state; if `experience-list` is called before terminal recording completes, retry briefly:

   ```powershell
   Invoke-RioPipe "submit-text" '{"clientSubmissionId":"stage4-manual-1","text":"Disposable Stage 4 objective."}'
   Invoke-RioPipe "experience-list" '{"scopeId":"local-user"}'
   ```

   Expected: `submit-text` succeeds with a task ID; after the worker completes, `experience-list` returns an `ExperienceSummary` item with the same task ID, `objective`, `outcome`, `status`, timestamps and `contentHash` but no summaries/children. Copy its `experienceId` and `contentHash` for the next checks.

4. Exercise sectioned get and correction:

   ```powershell
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"overview"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"objective"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"summaries"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"decisions"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"followups"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"entities"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"artifacts"}'
   Invoke-RioPipe "experience-correct" '{"scopeId":"local-user","experienceId":"<id>","operationId":"manual-correct-1","expectedContentHash":"<hash>","reasonCode":"user_correction","executionSummary":"Manual corrected summary.","outcomeSummary":null,"decisionSummary":null}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"summaries"}'
   ```

   Expected: each get returns exactly that section's fields; child sections return `items` and `continuationToken` (null when the page is complete); scalar sections omit `limit`/`continuationToken`. Correction returns `changedFields: ["executionSummary"]` and a new `contentHash`; `objective`/`objectiveHash` and `overview` timestamps/verification fields remain unchanged; re-sending the same correction request returns the recorded result, while a stale hash returns `conflict`.

5. Exercise scope denial, disabled/v1 gating, list filters/paging and delete on the disposable database:

   ```powershell
   Invoke-RioPipe "experience-list" '{"scopeId":"other-scope"}'
   Invoke-RioPipe "followup-list" '{"scopeId":"local-user"}'
   Invoke-RioPipe "experience-delete" '{"scopeId":"local-user","experienceId":"<id>","operationId":"manual-delete-1","reasonCode":"user_request"}'
   Invoke-RioPipe "experience-list" '{"scopeId":"local-user"}'
   Invoke-RioPipe "experience-get" '{"scopeId":"local-user","experienceId":"<id>","section":"overview"}'
   ```

   Expected: `other-scope` returns `scope_denied`; `followup-list` returns the configured-scope items (empty for a failed-task-only experience); delete returns `tombstoneId: "experience.delete:manual-delete-1"` and `alreadyDeleted: false`; repeating the identical delete returns `alreadyDeleted: true`; a different reason with the same operation ID returns `operation_id_conflict`; the list no longer contains the experience; get returns `not_found`.

6. Follow-up update check (requires an existing in-scope follow-up, e.g. from an approved partial agent run or a disposable fixture; Stage 4 has no follow-up-create IPC):

   ```powershell
   Invoke-RioPipe "followup-list" '{"scopeId":"local-user"}'
   Invoke-RioPipe "followup-update" '{"scopeId":"local-user","followUpId":"<followUpId>","operationId":"manual-fu-1","expectedVersion":"<version>","reasonCode":"user_accept","text":"<existing text>","dueUtc":null,"priority":"normal","state":"accepted"}'
   ```

   Expected: the returned item has `state: "accepted"`, `decidedBy: "owner"`, `updatedUtc` updated and a new `version`; replaying the same request returns the recorded result while state is unchanged; using the old `expectedVersion` for a different operation returns `conflict`; terminal states reject edits; `expired` is rejected as `conflict`.

7. Stop the runtime (Ctrl+C), review the disposable files, then remove only your temp directory. Do not delete the live database or backups. Record the observed results and any discrepancy for owner review.

## 7. Operational behavior and error mapping

| Condition | Error code |
| --- | --- |
| Unsupported protocol version | `unsupported_protocol` |
| v1 caller uses experience/follow-up operation | `unknown_operation` |
| Experience disabled | `feature_disabled` |
| Unknown/missing/duplicate field, bad JSON/UTF-8, bad enum/ID/hash/token, tampered/truncated/malformed/cross-bound/restart-invalidated continuation token, section/limit/token misuse, no-op, invalid filter range | `invalid_request` |
| Credential-like summary/text/priority content | `credential_like_input` |
| Request scope differs from configured scope | `scope_denied` |
| Unknown/deleted/out-of-scope target | `not_found` |
| Stale version/hash, disallowed transition, unsupported status, later-state replay | `conflict` |
| Reused operation ID with different parameters | `operation_id_conflict` |
| Serialized response/single item cannot fit budget | `result_too_large` |
| Unexpected store/exception | `storage_error` (fixed message; log exception type only) |

Audit events are content-free: `experience.deleted:<operationId>`, `experience.delete_conflict:<operationId>:<fingerprint>`, `followup.updated:<operationId>`, `followup.update_conflict:<operationId>:<fingerprint>`, `experience.corrected:<operationId>`, and `experience.correct_conflict:<operationId>:<fingerprint>`. Audit keys/types must match; key collisions with another event type are treated as conflicts, not overwrites. Mutation transactions roll back if audit insertion fails.

## 8. Troubleshooting

| Symptom | Cause | Action |
| --- | --- | --- |
| `feature_disabled` on valid v2 request | `Experience:Enabled=false` | Enable with a valid explicit `Experience:ScopeId` on the disposable check |
| `scope_denied` | Request `scopeId` does not equal configured `Experience:ScopeId` | Use the configured scope; do not add wildcard or client override behavior |
| `invalid_request` with no detailed message | Strict DTO/field/hash/token/range validation rejected the request, or a continuation token failed authentication/binding (including tokens from before a runtime restart) | Check exact field names/keys, enum spelling, lowercase 64-hex hashes, token characters and scalar-section restrictions; restart paging from the first page without modifying, reusing across filters/sections/families, or carrying cursors across runtime restarts |
| `result_too_large` | Response or single item cannot fit 32,768-byte envelope | Use page tokens/smaller limits or fewer child records; do not expect truncation or content echo |
| `conflict` on correction/follow-up | Stale content hash/version, disallowed transition, non-active status, or replay after state advanced | Re-read current record via `experience-get`/`followup-list`, use current hash/version and allowed state transition |
| `operation_id_conflict` | Operation ID reused with different parameters | Use a new operation ID for a different request; inspect content-free conflict audit |
| `not_found` after delete | Deleted experiences and owned follow-ups are invisible; proactive follow-ups survive | Expected; deleted task identities are not recreated |

## 9. Remaining limitations

- Owner manual black-box acceptance was reported by the owner as 23/23 `followup-update` assertions passed, including all `followup-update` cases (owner-reported evidence, not independently re-executed or witnessed by the coding agent; no acceptance transcript was stored in the repository). The procedure above remains available for repeat verification.
- Continuation tokens/cursors are intentionally runtime-instance-bound: the HMAC-SHA-256 key is generated in memory per store/runtime instance, never persisted, and invalidates outstanding cursors on runtime restart or key rotation. There is no cross-restart cursor continuity.
- No retrievable prior summary text/version history exists inside schema v2; audit retains only content-free hashes, changed field names and operation metadata.
- No UI/CLI client, experience-create IPC or follow-up-create IPC exists in Stage 4.
- Expiry-by-time and completed/dismissed follow-up retention cleanup remain future M5/retention work; `expired` is system-owned and never IPC-settable.
- Heavy multi-process SQLite contention stress is not separately covered; targeted concurrent correction, follow-up update and delete/update race tests are covered on disposable databases.
- The two pre-existing opt-in tests (live-model placeholder and section 11.8 real-database acceptance harness) remain skipped unless separately enabled and are not part of Stage 4 verification.
- Phase 4 M1b is accepted and complete for its approved scope (supporting evidence: `docs/PHASE_4_M1B_FINAL_CLOSEOUT_AUDIT.md`). Documented limitations above remain in place and were not fixed by closeout. Phase 4 M1c and M2-M6 remain unauthorized.
