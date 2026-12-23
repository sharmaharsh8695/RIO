using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Core;
using Rio.Memory;

namespace Rio.Persistence;

/// <summary>
/// Durable M1a memory store over the immutable Phase 4 v2 schema. Every mutating operation runs in
/// one transaction with its audit row; deletion removes dependent rows and never leaves deleted
/// content retrievable. No operation writes memory content to logs or audit details.
/// </summary>
public sealed class SqliteMemoryStore(
    SqliteDatabase database,
    IClock clock,
    IIdGenerator ids,
    MemoryOptions options) : IMemoryStore
{
    private const string ItemColumns = """
        memory_id, scope_id, category, subject, predicate, object_json, content, importance,
        confidence, sensitivity, epistemic_class, status, source_state, valid_from_utc,
        valid_to_utc, created_utc, updated_utc, last_accessed_utc, access_count, retention_class,
        expires_utc, source_kind, source_ref, source_trust, source_hash, extraction_method,
        model_ref, policy_version, content_hash, supersedes_memory_id, derived_stale
        """;

    public async Task<MemoryScope> EnsureScopeAsync(
        MemoryScopeKind kind,
        string scopeId,
        string? name,
        string? parentScopeId,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateScopeId(scopeId);
        if (name is not null && (name.Length > 128 || string.IsNullOrWhiteSpace(name)))
        {
            throw new MemoryValidationException("Scope name is invalid.");
        }

        if (parentScopeId is not null)
        {
            MemoryPolicy.ValidateScopeId(parentScopeId);
            if (string.Equals(parentScopeId, scopeId, StringComparison.Ordinal))
            {
                throw new MemoryValidationException("A scope cannot be its own parent.");
            }
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        if (parentScopeId is not null &&
            await GetScopeInternalAsync(connection, transaction, parentScopeId, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            throw new MemoryNotFoundException("Memory scope was not found.");
        }

        var existing = await GetScopeInternalAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.Kind != kind)
            {
                throw new MemoryValidationException("Scope kind does not match the existing scope.");
            }

            if (parentScopeId is not null && existing.ParentScopeId is not null &&
                !string.Equals(existing.ParentScopeId, parentScopeId, StringComparison.Ordinal))
            {
                throw new MemoryValidationException("Scope parent does not match the existing scope.");
            }

            if (name is not null && existing.Name is null)
            {
                await ExecuteAsync(connection, transaction,
                    "UPDATE MemoryScopes SET name=$name WHERE scope_id=$id;", cancellationToken,
                    ("$name", name), ("$id", scopeId)).ConfigureAwait(false);
                existing = existing with { Name = name };
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existing;
        }

        var now = clock.UtcNow;
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryScopes(scope_id, scope_kind, name, parent_scope_id, created_utc)
            VALUES ($id, $kind, $name, $parent, $now);
            """, cancellationToken,
            ("$id", scopeId), ("$kind", MemoryPolicy.ToWire(kind)), ("$name", name),
            ("$parent", parentScopeId), ("$now", MemoryPolicy.Format(now))).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryScope(scopeId, kind, name, parentScopeId, now);
    }

    public async Task<MemoryScope?> GetScopeAsync(string scopeId, CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await GetScopeInternalAsync(connection, null, scopeId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MemoryItem> AddAsync(MemoryDraft draft, CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateDraft(draft);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        if (await GetScopeInternalAsync(connection, transaction, draft.ScopeId, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            throw new MemoryNotFoundException("Memory scope was not found.");
        }

        var now = clock.UtcNow;
        var contentHash = MemoryPolicy.Hash(draft.Content);
        var duplicate = await FindDuplicateAsync(connection, transaction, draft, contentHash, cancellationToken)
            .ConfigureAwait(false);
        if (duplicate is not null)
        {
            await AddEvidenceInternalAsync(connection, transaction, duplicate.MemoryId,
                PrimaryEvidence(draft, contentHash, now), now, cancellationToken).ConfigureAwait(false);
            foreach (var evidence in draft.Evidence ?? [])
            {
                await AddEvidenceInternalAsync(connection, transaction, duplicate.MemoryId,
                    evidence, now, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return duplicate;
        }

        var expiresUtc = draft.ExpiresUtc ?? MemoryPolicy.ComputeExpiry(draft.RetentionClass, now);
        var status = IsExpired(now, draft.ValidToUtc, expiresUtc)
            ? MemoryStatus.Expired
            : MemoryPolicy.DefaultStatus(draft.EpistemicClass);
        var memoryId = ids.NewId();
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryItems(
                memory_id, scope_id, category, subject, predicate, object_json, content, importance,
                confidence, sensitivity, epistemic_class, status, source_state, valid_from_utc,
                valid_to_utc, created_utc, updated_utc, last_accessed_utc, access_count,
                retention_class, expires_utc, source_kind, source_ref, source_trust, source_hash,
                extraction_method, model_ref, policy_version, content_hash, supersedes_memory_id,
                derived_stale)
            VALUES (
                $id, $scope, $category, $subject, $predicate, $object, $content, $importance,
                $confidence, $sensitivity, $class, $status, 'active', $validFrom,
                $validTo, $created, $updated, NULL, 0,
                $retention, $expires, $sourceKind, $sourceRef, $sourceTrust, $sourceHash,
                $extraction, $modelRef, $policy, $contentHash, NULL,
                0);
            """, cancellationToken,
            ("$id", memoryId), ("$scope", draft.ScopeId), ("$category", MemoryPolicy.ToWire(draft.Category)),
            ("$subject", draft.Subject), ("$predicate", draft.Predicate),
            ("$object", RawJson(draft.ObjectJson)), ("$content", draft.Content),
            ("$importance", draft.Importance), ("$confidence", draft.Confidence),
            ("$sensitivity", MemoryPolicy.ToWire(draft.Sensitivity)),
            ("$class", MemoryPolicy.ToWire(draft.EpistemicClass)),
            ("$status", MemoryPolicy.ToWire(status)),
            ("$validFrom", NullableDate(draft.ValidFromUtc)), ("$validTo", NullableDate(draft.ValidToUtc)),
            ("$created", MemoryPolicy.Format(now)), ("$updated", MemoryPolicy.Format(now)),
            ("$retention", MemoryPolicy.ToWire(draft.RetentionClass)),
            ("$expires", NullableDate(expiresUtc)),
            ("$sourceKind", MemoryPolicy.ToWire(draft.SourceKind)), ("$sourceRef", draft.SourceRef),
            ("$sourceTrust", MemoryPolicy.ToWire(draft.SourceTrust)),
            ("$sourceHash", draft.SourceHash ?? contentHash),
            ("$extraction", MemoryPolicy.ToWire(draft.ExtractionMethod)),
            ("$modelRef", draft.ModelRef), ("$policy", draft.PolicyVersion),
            ("$contentHash", contentHash)).ConfigureAwait(false);

        await AddEvidenceInternalAsync(connection, transaction, memoryId,
            PrimaryEvidence(draft, contentHash, now), now, cancellationToken).ConfigureAwait(false);
        foreach (var evidence in draft.Evidence ?? [])
        {
            await AddEvidenceInternalAsync(connection, transaction, memoryId,
                evidence, now, cancellationToken).ConfigureAwait(false);
        }

        foreach (var entityId in draft.EntityIds ?? [])
        {
            MemoryPolicy.ValidateReference(entityId, nameof(draft.EntityIds));
            var entity = await GetEntityInternalAsync(connection, transaction, entityId, cancellationToken)
                .ConfigureAwait(false);
            if (entity is null || !string.Equals(entity.ScopeId, draft.ScopeId, StringComparison.Ordinal))
            {
                throw new MemoryValidationException("Entity was not found in the memory scope.");
            }

            await ExecuteAsync(connection, transaction, """
                INSERT OR IGNORE INTO MemoryItemEntities(memory_id, entity_id) VALUES ($memory, $entity);
                """, cancellationToken, ("$memory", memoryId), ("$entity", entityId)).ConfigureAwait(false);
        }

        await InsertAuditAsync(connection, transaction, "memory.created", null,
            $"memory.created:{memoryId}", new
            {
                memoryId,
                scopeId = draft.ScopeId,
                category = MemoryPolicy.ToWire(draft.Category),
                epistemicClass = MemoryPolicy.ToWire(draft.EpistemicClass)
            }, now, cancellationToken).ConfigureAwait(false);

        if (status == MemoryStatus.Active)
        {
            await DetectConflictsAsync(connection, transaction, memoryId, draft.ScopeId,
                draft.Subject, draft.Predicate, draft.ValidFromUtc, draft.ValidToUtc, contentHash,
                now, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await GetRequiredAsync(connection, null, memoryId, draft.ScopeId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemoryItem> UpdateAsync(
        string memoryId,
        string scopeId,
        string expectedVersion,
        MemoryEdit edit,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateEdit(edit);
        if (string.IsNullOrWhiteSpace(expectedVersion) || expectedVersion.Length > 128)
        {
            throw new MemoryValidationException("expectedVersion is invalid.");
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var current = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        if (current.Status is MemoryStatus.Superseded or MemoryStatus.Expired)
        {
            throw new MemoryConflictException("Only the current active version can be corrected.");
        }

        if (!string.Equals(current.ContentHash, expectedVersion, StringComparison.Ordinal))
        {
            throw new MemoryVersionConflictException("Memory changed since it was read.");
        }

        var newContentHash = MemoryPolicy.Hash(edit.Content);
        if (string.Equals(newContentHash, current.ContentHash, StringComparison.Ordinal))
        {
            throw new MemoryValidationException("The correction did not change the memory content.");
        }

        var newClass = edit.EpistemicClass ?? current.EpistemicClass;
        if (edit.EpistemicClass is { } requested && requested != current.EpistemicClass)
        {
            throw new MemoryValidationException(
                "A correction cannot change the epistemic class; use memory-confirm with independent evidence.");
        }

        var confidence = edit.Confidence ?? current.Confidence;
        MemoryPolicy.ValidateConfidenceCeiling(newClass, confidence);
        var sensitivity = edit.Sensitivity ?? current.Sensitivity;
        MemoryPolicy.ValidateSensitivity(sensitivity, MemorySourceTrust.TrustedUser);
        var retention = edit.RetentionClass ?? current.RetentionClass;
        MemoryPolicy.ValidateRetention(retention);
        var now = clock.UtcNow;
        var expiresUtc = edit.RetentionClass is null
            ? current.ExpiresUtc
            : MemoryPolicy.ComputeExpiry(retention, now);
        var validFrom = edit.ValidFromUtc ?? current.ValidFromUtc;
        var validTo = edit.ValidToUtc ?? current.ValidToUtc;
        MemoryPolicy.ValidateValidity(validFrom, validTo);

        var newId = ids.NewId();
        var status = IsExpired(now, validTo, expiresUtc) ? MemoryStatus.Expired : current.Status;
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryItems(
                memory_id, scope_id, category, subject, predicate, object_json, content, importance,
                confidence, sensitivity, epistemic_class, status, source_state, valid_from_utc,
                valid_to_utc, created_utc, updated_utc, last_accessed_utc, access_count,
                retention_class, expires_utc, source_kind, source_ref, source_trust, source_hash,
                extraction_method, model_ref, policy_version, content_hash, supersedes_memory_id,
                derived_stale)
            VALUES (
                $id, $scope, $category, $subject, $predicate, $object, $content, $importance,
                $confidence, $sensitivity, $class, $status, 'active', $validFrom,
                $validTo, $created, $updated, NULL, 0,
                $retention, $expires, $sourceKind, $sourceRef, $sourceTrust, $sourceHash,
                $extraction, $modelRef, $policy, $contentHash, $supersedes,
                0);
            """, cancellationToken,
            ("$id", newId), ("$scope", current.ScopeId),
            ("$category", MemoryPolicy.ToWire(current.Category)),
            ("$subject", edit.Subject ?? current.Subject),
            ("$predicate", edit.Predicate ?? current.Predicate),
            ("$object", edit.ObjectJson is null ? RawJson(current.ObjectJson) : RawJson(edit.ObjectJson)),
            ("$content", edit.Content), ("$importance", edit.Importance ?? current.Importance),
            ("$confidence", confidence), ("$sensitivity", MemoryPolicy.ToWire(sensitivity)),
            ("$class", MemoryPolicy.ToWire(newClass)), ("$status", MemoryPolicy.ToWire(status)),
            ("$validFrom", NullableDate(validFrom)), ("$validTo", NullableDate(validTo)),
            ("$created", MemoryPolicy.Format(now)), ("$updated", MemoryPolicy.Format(now)),
            ("$retention", MemoryPolicy.ToWire(retention)), ("$expires", NullableDate(expiresUtc)),
            ("$sourceKind", MemoryPolicy.ToWire(current.SourceKind)),
            ("$sourceRef", current.SourceRef),
            ("$sourceTrust", MemoryPolicy.ToWire(current.SourceTrust)),
            ("$sourceHash", newContentHash),
            ("$extraction", MemoryPolicy.ToWire(current.ExtractionMethod)),
            ("$modelRef", current.ModelRef), ("$policy", MemoryPolicy.CurrentPolicyVersion),
            ("$contentHash", newContentHash), ("$supersedes", memoryId)).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, """
            UPDATE MemoryItems SET status='superseded', updated_utc=$now,
                valid_to_utc=COALESCE(valid_to_utc, $now)
            WHERE memory_id=$id;
            """, cancellationToken, ("$now", MemoryPolicy.Format(now)), ("$id", memoryId))
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            UPDATE MemoryConflicts SET status='resolved', resolved_by='memory-update',
                resolved_utc=$now
            WHERE status='open' AND (memory_a_id=$id OR memory_b_id=$id);
            """, cancellationToken, ("$now", MemoryPolicy.Format(now)), ("$id", memoryId))
            .ConfigureAwait(false);
        await InsertLinkAsync(connection, transaction, memoryId, newId, MemoryLinkKind.Supersedes,
            now, cancellationToken).ConfigureAwait(false);

        // Carry the entity associations forward onto the corrected version. The superseded row keeps
        // its own historical associations; only same-scope entities are eligible.
        await ExecuteAsync(connection, transaction, """
            INSERT OR IGNORE INTO MemoryItemEntities(memory_id, entity_id)
            SELECT $new, link.entity_id
            FROM MemoryItemEntities link
            JOIN MemoryEntities entity ON entity.entity_id=link.entity_id
            WHERE link.memory_id=$old AND entity.scope_id=$scope;
            """, cancellationToken, ("$new", newId), ("$old", memoryId), ("$scope", current.ScopeId))
            .ConfigureAwait(false);

        var priorEvidence = await GetEvidenceInternalAsync(connection, transaction, memoryId,
            cancellationToken).ConfigureAwait(false);
        foreach (var evidence in priorEvidence)
        {
            await InsertEvidenceAsync(connection, transaction, ids.NewId(), newId, evidence.SourceKind,
                evidence.SourceRef, evidence.SourceTrust, evidence.AssertedUtc, evidence.ObservedUtc,
                evidence.FragmentHash, evidence.Independent, cancellationToken).ConfigureAwait(false);
        }

        await AddEvidenceInternalAsync(connection, transaction, newId, new MemoryEvidenceDraft
        {
            SourceKind = MemorySourceKind.UserExplicit,
            SourceRef = $"memory-update:{memoryId}",
            SourceTrust = MemorySourceTrust.TrustedUser,
            ObservedUtc = now,
            FragmentHash = newContentHash,
            Independent = true
        }, now, cancellationToken).ConfigureAwait(false);

        await InsertAuditAsync(connection, transaction, "memory.corrected", null,
            $"memory.corrected:{newId}", new
            {
                oldMemoryId = memoryId,
                newMemoryId = newId,
                scopeId = current.ScopeId,
                oldClass = MemoryPolicy.ToWire(current.EpistemicClass),
                newClass = MemoryPolicy.ToWire(newClass),
                reasonCode = edit.ReasonCode
            }, now, cancellationToken).ConfigureAwait(false);

        if (status == MemoryStatus.Active)
        {
            await DetectConflictsAsync(connection, transaction, newId, current.ScopeId,
                edit.Subject ?? current.Subject, edit.Predicate ?? current.Predicate,
                validFrom, validTo, newContentHash, now, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await GetRequiredAsync(connection, null, newId, current.ScopeId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemoryEvidence> AddEvidenceAsync(
        string memoryId,
        string scopeId,
        MemoryEvidenceDraft draft,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateEvidenceDraft(draft);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        _ = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        var now = clock.UtcNow;
        var evidence = await AddEvidenceInternalAsync(connection, transaction, memoryId, draft, now,
            cancellationToken).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, "memory.evidence_added", null, null, new
        {
            memoryId,
            scopeId,
            evidenceId = evidence.EvidenceId,
            sourceKind = MemoryPolicy.ToWire(evidence.SourceKind),
            sourceTrust = MemoryPolicy.ToWire(evidence.SourceTrust),
            independent = evidence.Independent
        }, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return evidence;
    }

    public async Task<IReadOnlyList<MemoryEvidence>> GetEvidenceAsync(
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        _ = await GetItemInternalAsync(connection, null, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        return await GetEvidenceInternalAsync(connection, null, memoryId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MemoryLink>> GetLinksAsync(
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        _ = await GetItemInternalAsync(connection, null, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT link_id, from_memory_id, to_memory_id, link_kind, created_utc
            FROM MemoryLinks
            WHERE from_memory_id=$id OR to_memory_id=$id
            ORDER BY created_utc, link_id;
            """;
        command.Parameters.AddWithValue("$id", memoryId);
        var links = new List<MemoryLink>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            links.Add(new MemoryLink(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                ParseEnum<MemoryLinkKind>(reader.GetString(3)),
                MemoryPolicy.Parse(reader.GetString(4))));
        }

        return links;
    }

    public async Task<MemoryItem> PromoteAsync(
        string memoryId,
        string scopeId,
        EpistemicClass newClass,
        string independentEvidenceRef,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateReference(independentEvidenceRef, nameof(independentEvidenceRef));
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var promoted = await PromoteInternalAsync(connection, transaction, memoryId, scopeId,
            newClass, independentEvidenceRef, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await GetRequiredAsync(connection, null, promoted.MemoryId, scopeId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemoryItem> ConfirmAsync(
        string memoryId,
        string scopeId,
        EpistemicClass newClass,
        string evidenceRef,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateReference(evidenceRef, nameof(evidenceRef));
        if (string.IsNullOrWhiteSpace(evidenceRef))
        {
            throw new MemoryValidationException("evidenceRef is required.");
        }

        if (newClass == EpistemicClass.VerifiedTaskOutcome)
        {
            throw new MemoryValidationException(
                "Owner confirmation cannot create a verified task outcome; it requires application-owned task evidence.");
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        _ = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        var now = clock.UtcNow;
        var evidence = await AddEvidenceInternalAsync(connection, transaction, memoryId,
            new MemoryEvidenceDraft
            {
                SourceKind = MemorySourceKind.UserExplicit,
                SourceRef = evidenceRef,
                SourceTrust = MemorySourceTrust.TrustedUser,
                ObservedUtc = now,
                FragmentHash = MemoryPolicy.Hash(evidenceRef),
                Independent = true
            }, now, cancellationToken).ConfigureAwait(false);
        var promoted = await PromoteInternalAsync(connection, transaction, memoryId, scopeId,
            newClass, evidence.EvidenceId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return await GetRequiredAsync(connection, null, promoted.MemoryId, scopeId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<MemoryItem?> GetAsync(
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await ExpireDueAsync(connection, transaction, scopeId, clock.UtcNow, cancellationToken)
            .ConfigureAwait(false);
        var item = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return item;
    }

    public async Task<MemoryPage> ListAsync(MemoryQuery query, CancellationToken cancellationToken)
    {
        ValidateQuery(query);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var now = clock.UtcNow;
        await ExpireDueAsync(connection, transaction, query.ScopeId, now, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeToken(query.ContinuationToken);
        var items = await QueryItemsAsync(connection, transaction, query, offset, query.Limit + 1,
            cancellationToken).ConfigureAwait(false);
        var hasMore = items.Count > query.Limit;
        if (hasMore)
        {
            items.RemoveAt(items.Count - 1);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryPage(items, hasMore ? EncodeToken(offset + query.Limit) : null);
    }

    public async Task<IReadOnlyList<MemoryConflict>> FindConflictsAsync(
        string scopeId,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.conflict_id, c.subject, c.predicate, c.memory_a_id, c.memory_b_id,
                   c.status, c.resolved_by, c.resolved_utc
            FROM MemoryConflicts c
            JOIN MemoryItems a ON a.memory_id=c.memory_a_id
            WHERE a.scope_id=$scope
            ORDER BY c.conflict_id;
            """;
        command.Parameters.AddWithValue("$scope", scopeId);
        var results = new List<MemoryConflict>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new MemoryConflict(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                ParseEnum<MemoryConflictStatus>(reader.GetString(5)),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : MemoryPolicy.Parse(reader.GetString(7))));
        }

        return results;
    }

    public async Task<MemoryEntity> EnsureEntityAsync(
        string scopeId,
        string canonicalName,
        string entityKind,
        IReadOnlyList<string>? aliases,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateReference(canonicalName, nameof(canonicalName));
        MemoryPolicy.ValidateReference(entityKind, nameof(entityKind));
        if (string.IsNullOrWhiteSpace(canonicalName) || canonicalName.Length > 256 ||
            string.IsNullOrWhiteSpace(entityKind) || entityKind.Length > 64)
        {
            throw new MemoryValidationException("Entity name or kind is invalid.");
        }

        aliases ??= [];
        if (aliases.Count > 32 || aliases.Any(alias => alias.Length is 0 or > 128))
        {
            throw new MemoryValidationException("Entity aliases are invalid.");
        }

        // Entity names, kinds and aliases are free-form user-supplied text and must not become an
        // unscreened storage location for credential-like content.
        MemoryPolicy.EnsureNoCredentialLikeContent([canonicalName, entityKind, .. aliases]);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        if (await GetScopeInternalAsync(connection, transaction, scopeId, cancellationToken)
                .ConfigureAwait(false) is null)
        {
            throw new MemoryNotFoundException("Memory scope was not found.");
        }

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = """
            SELECT entity_id, aliases_json FROM MemoryEntities
            WHERE scope_id=$scope AND canonical_name=$name COLLATE NOCASE AND entity_kind=$kind
            LIMIT 1;
            """;
        select.Parameters.AddWithValue("$scope", scopeId);
        select.Parameters.AddWithValue("$name", canonicalName);
        select.Parameters.AddWithValue("$kind", entityKind);
        string? entityId = null;
        string? existingAliases = null;
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entityId = reader.GetString(0);
                existingAliases = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }

        if (entityId is not null)
        {
            var merged = MergeAliases(existingAliases, aliases);
            await ExecuteAsync(connection, transaction,
                "UPDATE MemoryEntities SET aliases_json=$aliases WHERE entity_id=$id;", cancellationToken,
                ("$aliases", JsonSerializer.Serialize(merged, ContractJson.Options)), ("$id", entityId))
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MemoryEntity(entityId, scopeId, canonicalName, entityKind, merged);
        }

        entityId = ids.NewId();
        var aliasList = aliases.Distinct(StringComparer.Ordinal).ToArray();
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryEntities(entity_id, scope_id, canonical_name, entity_kind, aliases_json)
            VALUES ($id, $scope, $name, $kind, $aliases);
            """, cancellationToken,
            ("$id", entityId), ("$scope", scopeId), ("$name", canonicalName), ("$kind", entityKind),
            ("$aliases", JsonSerializer.Serialize(aliasList, ContractJson.Options))).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryEntity(entityId, scopeId, canonicalName, entityKind, aliasList);
    }

    public async Task<MemoryDeletionResult> DeleteAsync(
        string memoryId,
        string scopeId,
        string operationId,
        MemoryDeletionMode mode,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateMemoryId(memoryId);
        MemoryPolicy.ValidateScopeId(scopeId);
        MemoryPolicy.ValidateOperationId(operationId);
        MemoryPolicy.ValidateReasonCode(reasonCode);
        var tombstoneId = $"memory.delete:{operationId}";
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();

        var priorDetails = await ScalarAsync(connection, transaction,
            "SELECT details_json FROM AuditEvents WHERE event_key=$key;", cancellationToken,
            ("$key", tombstoneId)).ConfigureAwait(false);
        if (priorDetails is not null)
        {
            using var document = JsonDocument.Parse(priorDetails);
            var root = document.RootElement;
            var sameTarget = root.TryGetProperty("memoryId", out var priorMemory) &&
                string.Equals(priorMemory.GetString(), memoryId, StringComparison.Ordinal) &&
                root.TryGetProperty("scopeId", out var priorScope) &&
                string.Equals(priorScope.GetString(), scopeId, StringComparison.Ordinal) &&
                root.TryGetProperty("deletionMode", out var priorMode) &&
                string.Equals(priorMode.GetString(), MemoryPolicy.ToWire(mode), StringComparison.Ordinal);
            if (!sameTarget)
            {
                throw new MemoryOperationIdConflictException(
                    "operationId was already used for a different deletion.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new MemoryDeletionResult(memoryId, scopeId, tombstoneId, mode, AlreadyDeleted: true);
        }

        var item = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: true, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        var now = clock.UtcNow;
        await ExecuteAsync(connection, transaction, """
            UPDATE MemoryItems SET derived_stale=1
            WHERE memory_id IN (
                SELECT from_memory_id FROM MemoryLinks
                WHERE to_memory_id=$id AND link_kind='derived_from');
            """, cancellationToken, ("$id", memoryId)).ConfigureAwait(false);

        await DeleteDerivedRowsAsync(connection, transaction, memoryId, cancellationToken)
            .ConfigureAwait(false);

        if (mode == MemoryDeletionMode.Soft)
        {
            await ExecuteAsync(connection, transaction, """
                UPDATE MemoryItems SET status='deleted', content='', subject=NULL, predicate=NULL,
                    object_json=NULL, source_ref=NULL, model_ref=NULL, confidence=0,
                    updated_utc=$now, derived_stale=1
                WHERE memory_id=$id;
                """, cancellationToken, ("$now", MemoryPolicy.Format(now)), ("$id", memoryId))
                .ConfigureAwait(false);
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MemoryEvidence WHERE memory_id=$id;", cancellationToken, ("$id", memoryId))
                .ConfigureAwait(false);
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MemoryLinks WHERE from_memory_id=$id OR to_memory_id=$id;",
                cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MemoryItemEntities WHERE memory_id=$id;", cancellationToken, ("$id", memoryId))
                .ConfigureAwait(false);
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MemoryConflicts WHERE memory_a_id=$id OR memory_b_id=$id;",
                cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
        }
        else
        {
            await ExecuteAsync(connection, transaction,
                "DELETE FROM MemoryItems WHERE memory_id=$id;", cancellationToken, ("$id", memoryId))
                .ConfigureAwait(false);
        }

        await InsertAuditAsync(connection, transaction, "memory.deleted", null, tombstoneId, new
        {
            memoryId,
            scopeId,
            contentHash = item.ContentHash,
            deletionMode = MemoryPolicy.ToWire(mode),
            reasonCode,
            operationId,
            actor = "owner"
        }, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new MemoryDeletionResult(memoryId, scopeId, tombstoneId, mode, AlreadyDeleted: false);
    }

    public async Task<MemoryExportResult> ExportAsync(
        MemoryExportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        MemoryPolicy.ValidateScopeId(request.ScopeId);
        MemoryPolicy.ValidateExportName(request.DestinationName);
        MemoryPolicy.ValidateLimit(request.Limit, options.MaxExportItems);
        var root = options.ExportRoot;
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new MemoryValidationException("The memory export root is not configured.");
        }

        var rootFull = Path.GetFullPath(Environment.ExpandEnvironmentVariables(root));
        Directory.CreateDirectory(rootFull);
        if (OperatingSystem.IsWindows())
        {
            PerUserAclVerifier.VerifyDirectory(rootFull);
        }
        var destination = Path.GetFullPath(Path.Combine(rootFull, request.DestinationName));
        var relative = Path.GetRelativePath(rootFull, destination);
        if (Path.IsPathRooted(relative) || relative.StartsWith("..", StringComparison.Ordinal) ||
            Path.GetFileName(destination) != request.DestinationName)
        {
            throw new MemoryValidationException("Export destinationName escapes the export root.");
        }

        if (File.Exists(destination))
        {
            throw new MemoryExportExistsException("The export file already exists.");
        }

        var query = new MemoryQuery
        {
            ScopeId = request.ScopeId,
            Category = request.Category,
            Status = request.Status,
            Limit = request.Limit
        };
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var now = clock.UtcNow;
        await ExpireDueAsync(connection, transaction, request.ScopeId, now, cancellationToken)
            .ConfigureAwait(false);
        var items = await QueryItemsAsync(connection, transaction, query, 0, request.Limit + 1,
            cancellationToken).ConfigureAwait(false);
        var truncated = items.Count > request.Limit;
        if (truncated)
        {
            items.RemoveAt(items.Count - 1);
        }

        var exportItems = new List<ExportItem>(items.Count);
        foreach (var item in items)
        {
            var evidence = await GetEvidenceInternalAsync(connection, transaction, item.MemoryId,
                cancellationToken).ConfigureAwait(false);
            exportItems.Add(ToExportItem(item, evidence));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        var document = new ExportDocument(
            "rio.memory.export",
            1,
            request.ScopeId,
            MemoryPolicy.Format(now),
            truncated,
            exportItems);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, ContractJson.Options);
        if (bytes.Length > 16 * 1024 * 1024)
        {
            throw new MemoryExportTooLargeException("The export exceeds the bounded size limit.");
        }

        try
        {
            await using var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 16 * 1024, useAsync: true);
            await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(destination);
            throw;
        }

        await using (var auditConnection = await OpenAsync(cancellationToken).ConfigureAwait(false))
        await using (var auditTransaction = auditConnection.BeginTransaction())
        {
            await InsertAuditAsync(auditConnection, auditTransaction, "memory.exported", null, null, new
            {
                scopeId = request.ScopeId,
                itemCount = exportItems.Count,
                format = "json",
                truncated,
                destinationCategory = "owner_export_root"
            }, now, cancellationToken).ConfigureAwait(false);
            await auditTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return new MemoryExportResult(request.DestinationName, exportItems.Count, truncated, now);
    }

    private async Task<MemoryItem> PromoteInternalAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string memoryId,
        string scopeId,
        EpistemicClass newClass,
        string evidenceRef,
        CancellationToken cancellationToken)
    {
        if (!MemoryPolicy.IsPromotionTarget(newClass))
        {
            throw new MemoryValidationException(
                "Promotion may only target a confirmed fact, preference or verified outcome.");
        }

        var current = await GetItemInternalAsync(connection, transaction, memoryId, scopeId,
            includeDeleted: false, cancellationToken).ConfigureAwait(false)
            ?? throw new MemoryNotFoundException("Memory was not found.");
        if (current.Status is MemoryStatus.Superseded or MemoryStatus.Expired)
        {
            throw new MemoryConflictException("Only the current active version can be promoted.");
        }

        var openConflict = await ScalarAsync(connection, transaction, """
            SELECT conflict_id FROM MemoryConflicts
            WHERE status='open' AND (memory_a_id=$id OR memory_b_id=$id)
            LIMIT 1;
            """, cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
        if (openConflict is not null)
        {
            throw new MemoryConflictException(
                "An open conflict must be resolved before this memory can be promoted.");
        }

        if (newClass == current.EpistemicClass)
        {
            throw new MemoryConflictException("Memory already has the requested epistemic class.");
        }

        if (MemoryPolicy.EpistemicRank(newClass) < MemoryPolicy.EpistemicRank(current.EpistemicClass))
        {
            throw new MemoryConflictException("Promotion cannot lower the epistemic class.");
        }

        if (string.Equals(evidenceRef, memoryId, StringComparison.Ordinal))
        {
            throw new MemoryValidationException("A memory cannot promote itself.");
        }

        MemoryEvidence? evidence = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT evidence_id, memory_id, source_kind, source_ref, source_trust,
                       asserted_utc, observed_utc, fragment_hash, independent
                FROM MemoryEvidence WHERE evidence_id=$id AND memory_id=$memory LIMIT 1;
                """;
            command.Parameters.AddWithValue("$id", evidenceRef);
            command.Parameters.AddWithValue("$memory", memoryId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                evidence = ReadEvidence(reader);
            }
        }

        if (evidence is null)
        {
            throw new MemoryValidationException("Independent evidence was not found for this memory.");
        }

        if (!evidence.Independent)
        {
            throw new MemoryValidationException(
                "Promotion requires independent evidence, not the record itself.");
        }

        if (newClass == EpistemicClass.VerifiedTaskOutcome)
        {
            if (evidence.SourceTrust != MemorySourceTrust.System ||
                evidence.SourceKind != MemorySourceKind.TaskOutcome)
            {
                throw new MemoryValidationException(
                    "A verified task outcome requires independent application-verified task evidence.");
            }
        }
        else if (evidence.SourceTrust != MemorySourceTrust.TrustedUser)
        {
            throw new MemoryValidationException(
                "A confirmed fact or preference requires independent trusted-user evidence.");
        }

        var now = clock.UtcNow;
        await ExecuteAsync(connection, transaction, """
            UPDATE MemoryItems SET epistemic_class=$class, status='active', updated_utc=$now
            WHERE memory_id=$id;
            """, cancellationToken, ("$class", MemoryPolicy.ToWire(newClass)),
            ("$now", MemoryPolicy.Format(now)), ("$id", memoryId)).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, "memory.promoted", null, null, new
        {
            memoryId,
            scopeId,
            oldClass = MemoryPolicy.ToWire(current.EpistemicClass),
            newClass = MemoryPolicy.ToWire(newClass),
            evidenceId = evidence.EvidenceId
        }, now, cancellationToken).ConfigureAwait(false);
        return current with { EpistemicClass = newClass, Status = MemoryStatus.Active, UpdatedUtc = now };
    }

    private async Task DetectConflictsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string memoryId,
        string scopeId,
        string? subject,
        string? predicate,
        DateTimeOffset? validFromUtc,
        DateTimeOffset? validToUtc,
        string contentHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (subject is null || predicate is null)
        {
            return;
        }

        var candidates = new List<MemoryItem>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {ItemColumns} FROM MemoryItems
                WHERE scope_id=$scope AND status='active' AND source_state='active'
                  AND memory_id<>$id AND subject=$subject AND predicate=$predicate
                  AND source_trust IN ('trusted_user','system')
                ORDER BY created_utc, memory_id
                LIMIT 50;
                """;
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$id", memoryId);
            command.Parameters.AddWithValue("$subject", subject);
            command.Parameters.AddWithValue("$predicate", predicate);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                candidates.Add(ReadItem(reader));
            }
        }

        foreach (var candidate in candidates)
        {
            if (string.Equals(candidate.ContentHash, contentHash, StringComparison.Ordinal) ||
                !Overlaps(validFromUtc, validToUtc, candidate.ValidFromUtc, candidate.ValidToUtc))
            {
                continue;
            }

            var existing = await ScalarAsync(connection, transaction, """
                SELECT conflict_id FROM MemoryConflicts
                WHERE status='open'
                  AND ((memory_a_id=$a AND memory_b_id=$b) OR (memory_a_id=$b AND memory_b_id=$a))
                LIMIT 1;
                """, cancellationToken, ("$a", memoryId), ("$b", candidate.MemoryId)).ConfigureAwait(false);
            if (existing is not null)
            {
                continue;
            }

            var conflictId = ids.NewId();
            await ExecuteAsync(connection, transaction, """
                INSERT INTO MemoryConflicts(
                    conflict_id, subject, predicate, memory_a_id, memory_b_id, status,
                    resolved_by, resolved_utc)
                VALUES ($id, $subject, $predicate, $a, $b, 'open', NULL, NULL);
                """, cancellationToken, ("$id", conflictId), ("$subject", subject),
                ("$predicate", predicate), ("$a", memoryId), ("$b", candidate.MemoryId))
                .ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, """
                UPDATE MemoryItems SET epistemic_class='unknown_conflicting',
                    confidence=MIN(confidence, 40), updated_utc=$now
                WHERE memory_id IN ($a, $b);
                """, cancellationToken, ("$now", MemoryPolicy.Format(now)),
                ("$a", memoryId), ("$b", candidate.MemoryId)).ConfigureAwait(false);
            var ordered = string.CompareOrdinal(memoryId, candidate.MemoryId) < 0
                ? memoryId + ":" + candidate.MemoryId
                : candidate.MemoryId + ":" + memoryId;
            var eventKey = "memory.conflict:" + ordered;
            await InsertAuditAsync(connection, transaction, "memory.conflict_detected", null,
                eventKey, new
                {
                    memoryId,
                    otherMemoryId = candidate.MemoryId,
                    conflictId,
                    scopeId
                }, now, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<MemoryEvidence> AddEvidenceInternalAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string memoryId,
        MemoryEvidenceDraft draft,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        MemoryPolicy.ValidateEvidenceDraft(draft);
        var fragmentHash = draft.FragmentHash ?? MemoryPolicy.Hash(draft.SourceRef ?? string.Empty);
        var observed = draft.ObservedUtc ?? now;
        MemoryEvidence? existing = null;
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT evidence_id, memory_id, source_kind, source_ref, source_trust,
                       asserted_utc, observed_utc, fragment_hash, independent
                FROM MemoryEvidence
                WHERE memory_id=$memory AND source_kind=$kind
                  AND (source_ref=$ref OR (source_ref IS NULL AND $ref IS NULL))
                  AND source_trust=$trust AND fragment_hash=$hash
                LIMIT 1;
                """;
            command.Parameters.AddWithValue("$memory", memoryId);
            command.Parameters.AddWithValue("$kind", MemoryPolicy.ToWire(draft.SourceKind));
            command.Parameters.AddWithValue("$ref", (object?)draft.SourceRef ?? DBNull.Value);
            command.Parameters.AddWithValue("$trust", MemoryPolicy.ToWire(draft.SourceTrust));
            command.Parameters.AddWithValue("$hash", fragmentHash);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                existing = ReadEvidence(reader);
            }
        }

        if (existing is not null)
        {
            return existing;
        }

        var count = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM MemoryEvidence WHERE memory_id=$id;", cancellationToken,
            ("$id", memoryId)).ConfigureAwait(false);
        if (count >= MemoryPolicy.MaximumEvidencePerItem)
        {
            throw new MemoryConflictException("The memory has reached its evidence limit.");
        }

        var evidenceId = ids.NewId();
        await InsertEvidenceAsync(connection, transaction, evidenceId, memoryId, draft.SourceKind,
            draft.SourceRef, draft.SourceTrust, draft.AssertedUtc, observed, fragmentHash,
            draft.Independent, cancellationToken).ConfigureAwait(false);
        return new MemoryEvidence(evidenceId, memoryId, draft.SourceKind, draft.SourceRef,
            draft.SourceTrust, draft.AssertedUtc, observed, fragmentHash, draft.Independent);
    }

    private static async Task InsertEvidenceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string evidenceId,
        string memoryId,
        MemorySourceKind sourceKind,
        string? sourceRef,
        MemorySourceTrust sourceTrust,
        DateTimeOffset? assertedUtc,
        DateTimeOffset observedUtc,
        string fragmentHash,
        bool independent,
        CancellationToken cancellationToken)
    {
        // Every evidence row, including internally generated and copied evidence, passes the same
        // screening immediately before persistence.
        MemoryPolicy.EnsureNoCredentialLikeContent(sourceRef);
        MemoryPolicy.ValidateHash(fragmentHash, "fragmentHash");
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryEvidence(
                evidence_id, memory_id, source_kind, source_ref, source_trust, asserted_utc,
                observed_utc, fragment_hash, independent)
            VALUES ($id, $memory, $kind, $ref, $trust, $asserted, $observed, $hash, $independent);
            """, cancellationToken, ("$id", evidenceId), ("$memory", memoryId),
            ("$kind", MemoryPolicy.ToWire(sourceKind)), ("$ref", sourceRef),
            ("$trust", MemoryPolicy.ToWire(sourceTrust)), ("$asserted", NullableDate(assertedUtc)),
            ("$observed", MemoryPolicy.Format(observedUtc)), ("$hash", fragmentHash),
            ("$independent", independent ? 1 : 0)).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<MemoryEvidence>> GetEvidenceInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string memoryId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT evidence_id, memory_id, source_kind, source_ref, source_trust, asserted_utc,
                   observed_utc, fragment_hash, independent
            FROM MemoryEvidence WHERE memory_id=$id
            ORDER BY observed_utc, evidence_id;
            """;
        command.Parameters.AddWithValue("$id", memoryId);
        var results = new List<MemoryEvidence>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadEvidence(reader));
        }

        return results;
    }

    private async Task DeleteDerivedRowsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string memoryId,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, """
            DELETE FROM Embeddings WHERE owner_kind='memory' AND owner_id=$id;
            """, cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
        if (await TableExistsAsync(connection, transaction, "SearchIndex", cancellationToken)
                .ConfigureAwait(false))
        {
            await ExecuteAsync(connection, transaction, """
                DELETE FROM SearchIndex WHERE owner_kind='memory' AND owner_id=$id;
                """, cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
        }

        if (await TableExistsAsync(connection, transaction, "SearchTerms", cancellationToken)
                .ConfigureAwait(false))
        {
            await ExecuteAsync(connection, transaction, """
                DELETE FROM SearchTerms WHERE owner_kind='memory' AND owner_id=$id;
                """, cancellationToken, ("$id", memoryId)).ConfigureAwait(false);
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(connection, transaction,
            "SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name=$name LIMIT 1;",
            cancellationToken, ("$name", table)).ConfigureAwait(false);
        return value is not null;
    }

    private async Task<MemoryItem?> FindDuplicateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MemoryDraft draft,
        string contentHash,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ItemColumns} FROM MemoryItems
            WHERE scope_id=$scope AND status IN ('active','candidate') AND source_state='active'
              AND category=$category AND subject IS $subject AND predicate IS $predicate
              AND content_hash=$hash AND epistemic_class=$class AND source_trust=$trust
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$scope", draft.ScopeId);
        command.Parameters.AddWithValue("$category", MemoryPolicy.ToWire(draft.Category));
        command.Parameters.AddWithValue("$subject", (object?)draft.Subject ?? DBNull.Value);
        command.Parameters.AddWithValue("$predicate", (object?)draft.Predicate ?? DBNull.Value);
        command.Parameters.AddWithValue("$hash", contentHash);
        command.Parameters.AddWithValue("$class", MemoryPolicy.ToWire(draft.EpistemicClass));
        command.Parameters.AddWithValue("$trust", MemoryPolicy.ToWire(draft.SourceTrust));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    private async Task<List<MemoryItem>> QueryItemsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MemoryQuery query,
        int offset,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var sql = new StringBuilder($"""
            SELECT {ItemColumns} FROM MemoryItems
            WHERE scope_id=$scope AND status<>'deleted'
            """);
        command.Parameters.AddWithValue("$scope", query.ScopeId);
        if (query.Status == MemoryStatus.Deleted)
        {
            return [];
        }

        if (query.Status is { } status)
        {
            sql.Append(" AND status=$status");
            command.Parameters.AddWithValue("$status", MemoryPolicy.ToWire(status));
        }

        if (query.Category is { } category)
        {
            sql.Append(" AND category=$category");
            command.Parameters.AddWithValue("$category", MemoryPolicy.ToWire(category));
        }

        if (query.EpistemicClass is { } epistemic)
        {
            sql.Append(" AND epistemic_class=$class");
            command.Parameters.AddWithValue("$class", MemoryPolicy.ToWire(epistemic));
        }

        if (query.Sensitivity is { } sensitivity)
        {
            sql.Append(" AND sensitivity=$sensitivity");
            command.Parameters.AddWithValue("$sensitivity", MemoryPolicy.ToWire(sensitivity));
        }

        if (query.CreatedFromUtc is { } from)
        {
            sql.Append(" AND created_utc>=$from");
            command.Parameters.AddWithValue("$from", MemoryPolicy.Format(from));
        }

        if (query.CreatedToUtc is { } to)
        {
            sql.Append(" AND created_utc<=$to");
            command.Parameters.AddWithValue("$to", MemoryPolicy.Format(to));
        }

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            sql.Append(" AND instr(content, $text)>0");
            command.Parameters.AddWithValue("$text", query.Text);
        }

        sql.Append(" ORDER BY created_utc DESC, memory_id DESC LIMIT $limit OFFSET $offset;");
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        command.CommandText = sql.ToString();
        var items = new List<MemoryItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    private static async Task ExpireDueAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string scopeId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, """
            UPDATE MemoryItems SET status='expired', updated_utc=$now
            WHERE scope_id=$scope AND status IN ('active','candidate')
              AND ((expires_utc IS NOT NULL AND expires_utc<=$now)
                OR (valid_to_utc IS NOT NULL AND valid_to_utc<=$now));
            """, cancellationToken, ("$scope", scopeId), ("$now", MemoryPolicy.Format(now)))
            .ConfigureAwait(false);
    }

    private static async Task<MemoryItem?> GetItemInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string memoryId,
        string scopeId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ItemColumns} FROM MemoryItems
            WHERE memory_id=$id AND scope_id=$scope AND ($includeDeleted=1 OR status<>'deleted')
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", memoryId);
        command.Parameters.AddWithValue("$scope", scopeId);
        command.Parameters.AddWithValue("$includeDeleted", includeDeleted ? 1 : 0);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    private static async Task<MemoryItem> GetRequiredAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken) =>
        await GetItemInternalAsync(connection, transaction, memoryId, scopeId, includeDeleted: false,
            cancellationToken).ConfigureAwait(false)
        ?? throw new MemoryNotFoundException("Memory was not found.");

    private static async Task<MemoryScope?> GetScopeInternalAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string scopeId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT scope_id, scope_kind, name, parent_scope_id, created_utc
            FROM MemoryScopes WHERE scope_id=$id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", scopeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new MemoryScope(
            reader.GetString(0),
            ParseEnum<MemoryScopeKind>(reader.GetString(1)),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            MemoryPolicy.Parse(reader.GetString(4)));
    }

    private static async Task<MemoryEntity?> GetEntityInternalAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string entityId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT entity_id, scope_id, canonical_name, entity_kind, aliases_json
            FROM MemoryEntities WHERE entity_id=$id LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", entityId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var aliases = reader.IsDBNull(4)
            ? []
            : JsonSerializer.Deserialize<string[]>(reader.GetString(4), ContractJson.Options) ?? [];
        return new MemoryEntity(reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), aliases);
    }

    private static MemoryItem ReadItem(SqliteDataReader reader) => new()
    {
        MemoryId = reader.GetString(0),
        ScopeId = reader.GetString(1),
        Category = ParseEnum<MemoryCategory>(reader.GetString(2)),
        Subject = reader.IsDBNull(3) ? null : reader.GetString(3),
        Predicate = reader.IsDBNull(4) ? null : reader.GetString(4),
        ObjectJson = reader.IsDBNull(5)
            ? null
            : JsonDocument.Parse(reader.GetString(5)).RootElement.Clone(),
        Content = reader.GetString(6),
        Importance = reader.GetInt32(7),
        Confidence = reader.GetInt32(8),
        Sensitivity = ParseEnum<MemorySensitivity>(reader.GetString(9)),
        EpistemicClass = ParseEnum<EpistemicClass>(reader.GetString(10)),
        Status = ParseEnum<MemoryStatus>(reader.GetString(11)),
        SourceState = ParseEnum<MemorySourceState>(reader.GetString(12)),
        ValidFromUtc = reader.IsDBNull(13) ? null : MemoryPolicy.Parse(reader.GetString(13)),
        ValidToUtc = reader.IsDBNull(14) ? null : MemoryPolicy.Parse(reader.GetString(14)),
        CreatedUtc = MemoryPolicy.Parse(reader.GetString(15)),
        UpdatedUtc = MemoryPolicy.Parse(reader.GetString(16)),
        LastAccessedUtc = reader.IsDBNull(17) ? null : MemoryPolicy.Parse(reader.GetString(17)),
        AccessCount = reader.GetInt32(18),
        RetentionClass = ParseEnum<RetentionClass>(reader.GetString(19)),
        ExpiresUtc = reader.IsDBNull(20) ? null : MemoryPolicy.Parse(reader.GetString(20)),
        SourceKind = ParseEnum<MemorySourceKind>(reader.GetString(21)),
        SourceRef = reader.IsDBNull(22) ? null : reader.GetString(22),
        SourceTrust = ParseEnum<MemorySourceTrust>(reader.GetString(23)),
        SourceHash = reader.IsDBNull(24) ? null : reader.GetString(24),
        ExtractionMethod = ParseEnum<MemoryExtractionMethod>(reader.GetString(25)),
        ModelRef = reader.IsDBNull(26) ? null : reader.GetString(26),
        PolicyVersion = reader.GetString(27),
        ContentHash = reader.GetString(28),
        SupersedesMemoryId = reader.IsDBNull(29) ? null : reader.GetString(29),
        DerivedStale = reader.GetInt32(30) != 0
    };

    private static MemoryEvidence ReadEvidence(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        ParseEnum<MemorySourceKind>(reader.GetString(2)),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        ParseEnum<MemorySourceTrust>(reader.GetString(4)),
        reader.IsDBNull(5) ? null : MemoryPolicy.Parse(reader.GetString(5)),
        MemoryPolicy.Parse(reader.GetString(6)),
        reader.GetString(7),
        reader.GetInt32(8) != 0);

    private static MemoryEvidenceDraft PrimaryEvidence(
        MemoryDraft draft,
        string contentHash,
        DateTimeOffset now) => new()
    {
        SourceKind = draft.SourceKind,
        SourceRef = draft.SourceRef,
        SourceTrust = draft.SourceTrust,
        AssertedUtc = draft.ValidFromUtc,
        ObservedUtc = now,
        FragmentHash = draft.SourceHash ?? contentHash,
        Independent = MemoryPolicy.IsTrustedSource(draft.SourceTrust)
    };

    private async Task InsertLinkAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string fromMemoryId,
        string toMemoryId,
        MemoryLinkKind kind,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, """
            INSERT INTO MemoryLinks(link_id, from_memory_id, to_memory_id, link_kind, created_utc)
            VALUES ($id, $from, $to, $kind, $now);
            """, cancellationToken, ("$id", ids.NewId()), ("$from", fromMemoryId),
            ("$to", toMemoryId), ("$kind", MemoryPolicy.ToWire(kind)),
            ("$now", MemoryPolicy.Format(now))).ConfigureAwait(false);
    }

    private static async Task InsertAuditAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventType,
        string? taskId,
        string? eventKey,
        object details,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(details, ContractJson.Options);
        await ExecuteAsync(connection, transaction, """
            INSERT OR IGNORE INTO AuditEvents(
                task_id, event_type, correlation_id, details_json, created_utc, event_key)
            VALUES ($task, $type, NULL, $details, $now, $key);
            """, cancellationToken, ("$task", taskId), ("$type", eventType),
            ("$details", json), ("$now", MemoryPolicy.Format(now)), ("$key", eventKey))
            .ConfigureAwait(false);
    }

    private static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string?> ScalarAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task<long> ScalarLongAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        var text = await ScalarAsync(connection, transaction, sql, cancellationToken, parameters)
            .ConfigureAwait(false);
        return text is null ? 0 : long.Parse(text, CultureInfo.InvariantCulture);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static void ValidateQuery(MemoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        MemoryPolicy.ValidateScopeId(query.ScopeId);
        MemoryPolicy.ValidateLimit(query.Limit, MemoryPolicy.MaximumListLimit);
        if (query.CreatedFromUtc is { } from && query.CreatedToUtc is { } to && to < from)
        {
            throw new MemoryValidationException("CreatedToUtc must not be before CreatedFromUtc.");
        }

        if (query.Text is { Length: > MemoryPolicy.MaximumContentBytes })
        {
            throw new MemoryValidationException("text exceeds the allowed size.");
        }
    }

    private static bool IsExpired(
        DateTimeOffset now,
        DateTimeOffset? validToUtc,
        DateTimeOffset? expiresUtc) =>
        (validToUtc is { } validTo && validTo <= now) ||
        (expiresUtc is { } expires && expires <= now);

    private static bool Overlaps(
        DateTimeOffset? aFrom,
        DateTimeOffset? aTo,
        DateTimeOffset? bFrom,
        DateTimeOffset? bTo) =>
        (aFrom is null || bTo is null || aFrom < bTo) &&
        (bFrom is null || aTo is null || bFrom < aTo);

    private static string? RawJson(JsonElement? value) =>
        value is { ValueKind: not JsonValueKind.Undefined } element ? element.GetRawText() : null;

    private static string? NullableDate(DateTimeOffset? value) =>
        value is { } date ? MemoryPolicy.Format(date) : null;

    private static T ParseEnum<T>(string text) where T : struct, Enum =>
        MemoryPolicy.TryParseWire<T>(text, out var value)
            ? value
            : throw new InvalidOperationException("Stored memory data is invalid.");

    private static string EncodeToken(int offset) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(offset.ToString(CultureInfo.InvariantCulture)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static int DecodeToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return 0;
        }

        try
        {
            var normalized = token.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + (4 - normalized.Length % 4) % 4, '=');
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var offset) &&
                offset is >= 0 and <= 1_000_000
                ? offset
                : throw new MemoryValidationException("continuationToken is invalid.");
        }
        catch (FormatException)
        {
            throw new MemoryValidationException("continuationToken is invalid.");
        }
    }

    private static IReadOnlyList<string> MergeAliases(string? existingJson, IReadOnlyList<string> aliases)
    {
        var merged = new List<string>();
        if (!string.IsNullOrWhiteSpace(existingJson))
        {
            try
            {
                merged.AddRange(JsonSerializer.Deserialize<string[]>(existingJson, ContractJson.Options) ?? []);
            }
            catch (JsonException)
            {
                // Ignore malformed legacy aliases; the canonical entity remains valid.
            }
        }

        foreach (var alias in aliases)
        {
            if (!merged.Contains(alias, StringComparer.Ordinal))
            {
                merged.Add(alias);
            }
        }

        return merged;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static ExportItem ToExportItem(MemoryItem item, IReadOnlyList<MemoryEvidence> evidence) =>
        new(
            item.MemoryId,
            item.ScopeId,
            MemoryPolicy.ToWire(item.Category),
            item.Subject,
            item.Predicate,
            item.ObjectJson,
            item.Content,
            item.Importance,
            item.Confidence,
            MemoryPolicy.ToWire(item.Sensitivity),
            MemoryPolicy.ToWire(item.EpistemicClass),
            MemoryPolicy.ToWire(item.Status),
            MemoryPolicy.ToWire(item.SourceState),
            NullableDate(item.ValidFromUtc),
            NullableDate(item.ValidToUtc),
            MemoryPolicy.Format(item.CreatedUtc),
            MemoryPolicy.Format(item.UpdatedUtc),
            MemoryPolicy.ToWire(item.RetentionClass),
            NullableDate(item.ExpiresUtc),
            new ExportSource(
                MemoryPolicy.ToWire(item.SourceKind),
                item.SourceRef,
                MemoryPolicy.ToWire(item.SourceTrust),
                item.SourceHash,
                MemoryPolicy.ToWire(item.ExtractionMethod),
                item.ModelRef),
            item.ContentHash,
            item.SupersedesMemoryId,
            evidence.Select(row => new ExportEvidence(
                row.EvidenceId,
                MemoryPolicy.ToWire(row.SourceKind),
                row.SourceRef,
                MemoryPolicy.ToWire(row.SourceTrust),
                NullableDate(row.AssertedUtc),
                MemoryPolicy.Format(row.ObservedUtc),
                row.FragmentHash,
                row.Independent)).ToArray());

    private sealed record ExportDocument(
        string Format,
        int SchemaVersion,
        string ScopeId,
        string ExportedUtc,
        bool Truncated,
        IReadOnlyList<ExportItem> Items);

    private sealed record ExportItem(
        string MemoryId,
        string ScopeId,
        string Category,
        string? Subject,
        string? Predicate,
        JsonElement? ObjectJson,
        string Content,
        int Importance,
        int Confidence,
        string Sensitivity,
        string EpistemicClass,
        string Status,
        string SourceState,
        string? ValidFromUtc,
        string? ValidToUtc,
        string CreatedUtc,
        string UpdatedUtc,
        string RetentionClass,
        string? ExpiresUtc,
        ExportSource Source,
        string ContentHash,
        string? SupersedesMemoryId,
        IReadOnlyList<ExportEvidence> Evidence);

    private sealed record ExportSource(
        string Kind,
        string? Reference,
        string Trust,
        string? Hash,
        string ExtractionMethod,
        string? ModelReference);

    private sealed record ExportEvidence(
        string EvidenceId,
        string SourceKind,
        string? SourceReference,
        string SourceTrust,
        string? AssertedUtc,
        string ObservedUtc,
        string FragmentHash,
        bool Independent);
}
