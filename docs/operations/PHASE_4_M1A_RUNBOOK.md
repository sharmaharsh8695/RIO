# RIO - Phase 4 M1a Memory Runbook

Status: M1a implemented, memory disabled by default. Applies to schema v2 only. Revised 2026-12-18 after final metadata validation hardening (SHA-256 format checks and metadata screening); earlier revisions 2026-12-15 covered evidence/entity credential screening and entity-association preservation on correction.
Related documents: `docs/architecture/PHASE_4_SPECIFICATION.md`, `docs/PHASE_4_M1A_IMPLEMENTATION_REPORT.md`, `docs/DECISIONS.md` D-021.

## 1. Scope

M1a provides durable memory persistence and IPC v2 memory operations:

- `memory-list` - bounded, deterministic list (no ranking, no content in summaries).
- `memory-get` - full record with evidence and links.
- `memory-update` - versioned correction using the current `contentHash` as `expectedVersion`.
- `memory-confirm` - owner confirmation with independent evidence and promotion to a confirmed class.
- `memory-delete` - soft or hard deletion with operation-scoped tombstone idempotency.
- `memory-export` - bounded JSON export under the owner-approved export root.

Creation is application-owned through `IMemoryStore.AddAsync`; M1a intentionally has no `memory-create` IPC operation. There is no UI and no automatic extraction.

Not in M1a: embeddings/vector search, retrieval ranking, context assembly, experience generation, artifacts, approvals, proactive events, Windows automation, background observation.

## 2. Configuration

Defaults in `src/Rio.Runtime/appsettings.json`:

```json
"Memory": {
  "Enabled": false,
  "ExportRoot": "%LOCALAPPDATA%\\RIO\\exports"
}
```

Optional keys:

- `Memory:Enabled` - default `false`. When false, memory operations are neither advertised nor accepted (`feature_disabled`).
- `Memory:ExportRoot` - default `%LOCALAPPDATA%\RIO\exports`. Export file names are restricted to `<token>.json`; paths may not escape this root.
- `Memory:MaxExportItems` - default `500`; an export request above this bound is rejected.
- `RIO_DATABASE_PATH` - database override used by the host. For non-production checks, point this at a disposable database path. Never point tests or runbooks at `%LOCALAPPDATA%\RIO\state.db`.

Environment-variable override example for a disposable check (PowerShell):

```powershell
$env:RIO_DATABASE_PATH = "$env:TEMP\rio-m1a-check\state.db"
$env:Memory__Enabled = "true"
$env:Migration__AutoApply = "true"
dotnet run --project src\Rio.Runtime
```

`Migration:AutoApply` must remain `false` for any real database. For a brand-new disposable database created directly at v2, `true` is acceptable. An existing v1 database refuses startup with `migration_required` unless a separately approved migration procedure is used.

## 3. IPC negotiation

- Current protocol version: `2`. Supported range: `1`-`2`.
- Responses echo the request protocol version when it is supported; an unsupported request receives the runtime's current version and `unsupported_protocol`.
- v1 callers always see only `health`, `submit-text`, `get-task`, `cancel-task`.
- v2 `health` advertises the six memory operations only when `Memory:Enabled=true`.

## 4. Verification procedure (disposable data only)

1. Build: `dotnet build Rio.sln -v minimal --nologo` - expect 0 warnings, 0 errors.
2. Focused persistence tests: `dotnet test tests\Rio.Persistence.Tests\Rio.Persistence.Tests.csproj --filter "FullyQualifiedName~Memory"` - expect all pass (87 on 2026-12-18).
3. Focused runtime tests: `dotnet test tests\Rio.Runtime.IntegrationTests\Rio.Runtime.IntegrationTests.csproj --filter "FullyQualifiedName~MemoryIpc"` - expect all pass.
4. Full suite: `dotnet test Rio.sln --nologo` - expect 274 passed, 2 opt-in skips (numbers valid on 2026-12-18).
5. Default-disabled check: start with the default configuration and a disposable database; send `health` at v2. Expect only the four v1 operations. Send `memory-list`; expect `feature_disabled`.
6. Enabled check: set `Memory__Enabled=true` on the disposable database; send `health` at v2. Expect all six memory operations. Send the same health at v1; expect only the four v1 operations and protocol version 1.

A simple v2 client can be built from `Rio.Contracts` (`IpcRequestEnvelope`, `ContractJson.Options`) and `Rio.Transport.NamedPipes.NamedPipeClient`. Memory operations are exercised directly in `tests/Rio.Runtime.IntegrationTests/MemoryIpcTests.cs`.

## 5. Operational behavior

### Create (application-owned)

`IMemoryStore.AddAsync(MemoryDraft)` requires:

- an existing scope (`EnsureScopeAsync`), never an implicit scope;
- an epistemic class bound to compatible provenance: user facts/intentions/preferences require trusted user provenance; verified task outcomes require application/task provenance; external claims require untrusted external provenance; model candidates require model provenance and model-assisted extraction;
- confidence within the class ceiling; model candidates and external claims start as candidates;
- no credential-like content in `content`, subject/predicate, object JSON, the primary `sourceRef`, `modelRef` or `policyVersion`;
- evidence drafts supplied with the record pass the same credential screening on their `sourceRef` as standalone evidence, and any supplied evidence `fragmentHash` passes the same SHA-256 format check as standalone evidence;
- `sourceHash` and evidence `fragmentHash`, when supplied, are exactly 64 hexadecimal characters (a SHA-256 digest, as produced by `MemoryPolicy.Hash`); arbitrary text is rejected rather than stored. When omitted, the store derives the digest from the content hash or source reference;
- entity canonical names, entity kinds and aliases are screened for credential-like content;
- no ephemeral retention on durable items.

Duplicate facts (same scope, category, subject/predicate, content hash, class and trust) merge into one row and add only new evidence.

### Read and list

- List returns summaries without content, ordered deterministically by `created_utc DESC, memory_id DESC`.
- Page size is 1-200. Continuation tokens are opaque base64 offsets.
- Reads and lists mark due rows `expired` before returning; deleted rows are never returned.
- `memory-get` returns the full record, evidence rows (hash/ref/trust/timestamps/independence) and links.

### Correct

`memory-update` requires the current `contentHash` as `expectedVersion`.

- A stale token returns `conflict`.
- A correction that does not change content is rejected.
- Corrections create a new memory version, mark the old row `superseded`, and record a `supersedes` link.
- Corrections copy the superseded version's same-scope entity associations onto the new version; the old row keeps its historical associations. The whole correction is one transaction, so a failed correction leaves the original and its associations unchanged.
- Corrections cannot change the epistemic class; use `memory-confirm` with independent evidence.
- A correction cannot lower confidence below the class ceiling (confidence is validated against the unchanged class).

### Confirm and promote

- `memory-confirm` records trusted-user evidence and promotes to confirmed fact, preference or verified outcome. The model cannot call this path. The evidence reference is credential-screened before it is stored.
- Application-owned promotion requires an already-recorded independent evidence row from a trusted user or the system; model-inferred evidence, non-independent evidence and self-promotion are rejected.
- Promotion never lowers the epistemic rank and only targets confirmed fact, preference or verified outcome.

### Conflicts

Two active trusted records in the same scope with the same subject/predicate, different content and overlapping validity produce a durable open `MemoryConflicts` row. Both rows become `unknown_conflicting` with confidence at most 40; content is preserved and never silently overwritten. M1a exposes conflicts only through the store (`FindConflictsAsync`), not through IPC.

### Delete

- `memory-delete` requires `scopeId`, `memoryId`, `operationId`, `mode` (`soft` or `hard`) and `reasonCode`.
- Soft: scrubs `content`, `subject`, `predicate`, `objectJson`, `sourceRef`, `modelRef`, sets `status=deleted`, removes evidence, links, entity joins, conflicts, embeddings and FTS/SearchTerms rows, and flags `derived_from` dependents stale.
- Hard: removes the row; foreign keys cascade evidence/links/conflicts/entity joins.
- Tombstone identity is `AuditEvents.event_key = memory.delete:{operationId}`. A repeat with the same target and mode returns `alreadyDeleted`; reusing the operation ID for a different target or mode returns `operation_id_conflict`.
- Audit `details_json` contains identifiers, content hash, mode, reason code and actor only. It never contains deleted memory content.

### Export

- `memory-export` requires `scopeId` and `destinationName`; optional `format` (`json` only), `category`, `status`, `limit`.
- The file is created with `CreateNew` under `Memory:ExportRoot`; overwrite and path escape are rejected.
- Export excludes deleted rows, includes evidence summaries, and writes a content-free `memory.exported` audit event.
- Export files are owner data. Review them before sharing; they are not automatically deleted.

## 6. Troubleshooting

| Symptom | Cause | Action |
| --- | --- | --- |
| `feature_disabled` | `Memory:Enabled=false` | Enable explicitly for the intended environment; keep default off otherwise. |
| `unknown_operation` | v1 request used a memory operation | Send the request at protocol v2. |
| `invalid_request` | Unknown/duplicate field, invalid enum wire name, bad limit, credential-like content, or a hash that is not 64 hexadecimal characters | Correct the payload; wire values are strict lower snake case and hashes are SHA-256 hex digests. |
| `not_found` | Memory missing, wrong scope, or soft-deleted | Verify scope and current memory ID; superseded versions remain readable, deleted ones do not. |
| `conflict` on update | Stale `expectedVersion` | Re-read the item and use its current `contentHash`. |
| `conflict` on export | Destination file exists | Choose a new file name; exports are never overwritten. |
| `operation_id_conflict` | Reused deletion operation ID with a different target/mode | Use a new operation ID per distinct deletion. |
| `storage_error` | Unexpected database failure | Check host logs (sanitized); do not point diagnostics at the live database. |

## 7. Safety rules

- Never open, migrate, delete or export from the owner's real `%LOCALAPPDATA%\RIO\state.db` during development or testing.
- Use disposable databases under the OS temp directory and delete them only after the run is complete.
- Do not add automatic extraction, embeddings or model-driven promotion without a new approved milestone.
- Do not weaken credential screening, scope checks, exact-field validation or the disabled default.
- Do not edit schema v2; a genuine schema defect requires a new migration (v3) or an owner-approved correction procedure.
