using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Rio.Core;

namespace Rio.Persistence;

/// <summary>
/// The single immutable Phase 4 schema v2 migration. Later milestones must add a new numbered
/// migration instead of editing this file. The SQL here is the implementation of Appendix A of
/// <c>docs/architecture/PHASE_4_SPECIFICATION.md</c>.
/// </summary>
internal static class SchemaV2
{
    public const int Version = 2;

    public const string MigrationId = "v2";

    public static readonly IReadOnlyList<string> Phase4Tables =
    [
        "SchemaMigrations",
        "MemoryScopes",
        "MemoryItems",
        "MemoryEvidence",
        "MemoryLinks",
        "MemoryConflicts",
        "MemoryEntities",
        "MemoryItemEntities",
        "TaskExperiences",
        "ExperienceDecisions",
        "ExperienceEntities",
        "ExperienceArtifacts",
        "Artifacts",
        "ArtifactLocations",
        "ArtifactText",
        "ArtifactEntities",
        "ArtifactTombstones",
        "ApprovalRequests",
        "ScopeGrants",
        "EventSubscriptions",
        "EventOccurrences",
        "EventContextLinks",
        "Notifications",
        "FollowUps",
        "ContextManifests",
        "Embeddings"
    ];

    private const string RebuildTasksSql = """
        CREATE TABLE Tasks_v2 (
            task_id TEXT PRIMARY KEY NOT NULL,
            session_id TEXT NOT NULL REFERENCES Sessions(session_id),
            client_submission_id TEXT NOT NULL UNIQUE,
            payload_hash TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('queued','running','awaiting_approval','cancel_requested','succeeded','failed','canceled','interrupted','needs_review')),
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL,
            result_json TEXT NULL,
            error_code TEXT NULL,
            error_message TEXT NULL,
            cancellation_requested INTEGER NOT NULL DEFAULT 0 CHECK (cancellation_requested IN (0,1))
        );

        INSERT INTO Tasks_v2(
            task_id, session_id, client_submission_id, payload_hash, state, created_utc, updated_utc,
            result_json, error_code, error_message, cancellation_requested)
        SELECT
            task_id, session_id, client_submission_id, payload_hash, state, created_utc, updated_utc,
            result_json, error_code, error_message, cancellation_requested
        FROM Tasks;

        DROP TABLE Tasks;
        ALTER TABLE Tasks_v2 RENAME TO Tasks;
        CREATE INDEX IX_Tasks_State_CreatedUtc ON Tasks(state, created_utc);
        """;

    private const string AuditEventsSql = """
        ALTER TABLE AuditEvents ADD COLUMN event_key TEXT NULL;
        CREATE UNIQUE INDEX UX_AuditEvents_EventKey
            ON AuditEvents(event_key) WHERE event_key IS NOT NULL;
        """;

    private const string CreateTablesSql = """
        CREATE TABLE SchemaMigrations (
            migration_id TEXT PRIMARY KEY,
            from_version INTEGER NOT NULL,
            to_version INTEGER NOT NULL,
            applied_utc TEXT NOT NULL,
            backup_ref TEXT NULL,
            checksum TEXT NOT NULL
        );

        CREATE TABLE MemoryScopes (
            scope_id TEXT PRIMARY KEY,
            scope_kind TEXT NOT NULL CHECK (scope_kind IN ('user','project','task','session')),
            name TEXT NULL,
            parent_scope_id TEXT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
            created_utc TEXT NOT NULL
        );

        CREATE TABLE MemoryItems (
            memory_id TEXT PRIMARY KEY,
            scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
            category TEXT NOT NULL CHECK (category IN ('semantic','episodic','project','procedural')),
            subject TEXT NULL,
            predicate TEXT NULL,
            object_json TEXT NULL,
            content TEXT NOT NULL,
            importance INTEGER NOT NULL,
            confidence INTEGER NOT NULL,
            sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
            epistemic_class TEXT NOT NULL CHECK (epistemic_class IN (
                'confirmed_user_fact','user_intention','user_preference','verified_task_outcome',
                'external_claim','model_inferred_candidate','unknown_conflicting')),
            status TEXT NOT NULL CHECK (status IN
                ('candidate','active','superseded','contradicted','deleted','expired')),
            source_state TEXT NOT NULL DEFAULT 'active' CHECK (source_state IN ('active','source_deleted')),
            valid_from_utc TEXT NULL,
            valid_to_utc TEXT NULL,
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL,
            last_accessed_utc TEXT NULL,
            access_count INTEGER NOT NULL DEFAULT 0,
            retention_class TEXT NOT NULL CHECK (retention_class IN
                ('ephemeral','short','standard','long','permanent')),
            expires_utc TEXT NULL,
            source_kind TEXT NOT NULL,
            source_ref TEXT NULL,
            source_trust TEXT NOT NULL CHECK (source_trust IN
                ('trusted_user','system','untrusted_external','model_inferred')),
            source_hash TEXT NULL,
            extraction_method TEXT NOT NULL,
            model_ref TEXT NULL,
            policy_version TEXT NOT NULL,
            content_hash TEXT NOT NULL,
            supersedes_memory_id TEXT NULL,
            derived_stale INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IX_MemoryItems_ScopeStatus ON MemoryItems(scope_id, status);
        CREATE INDEX IX_MemoryItems_Subject ON MemoryItems(scope_id, subject, predicate);
        CREATE INDEX IX_MemoryItems_Expiry ON MemoryItems(expires_utc) WHERE expires_utc IS NOT NULL;
        CREATE INDEX IX_MemoryItems_ContentHash ON MemoryItems(content_hash);

        CREATE TABLE MemoryEvidence (
            evidence_id TEXT PRIMARY KEY,
            memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            source_kind TEXT NOT NULL,
            source_ref TEXT NULL,
            source_trust TEXT NOT NULL,
            asserted_utc TEXT NULL,
            observed_utc TEXT NOT NULL,
            fragment_hash TEXT NOT NULL,
            independent INTEGER NOT NULL DEFAULT 0
        );
        CREATE INDEX IX_MemoryEvidence_Memory ON MemoryEvidence(memory_id);

        CREATE TABLE MemoryLinks (
            link_id TEXT PRIMARY KEY,
            from_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            to_memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            link_kind TEXT NOT NULL CHECK (link_kind IN ('related','supersedes','derived_from','contradicts')),
            created_utc TEXT NOT NULL
        );

        CREATE TABLE MemoryConflicts (
            conflict_id TEXT PRIMARY KEY,
            subject TEXT NULL,
            predicate TEXT NULL,
            memory_a_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            memory_b_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            status TEXT NOT NULL CHECK (status IN ('open','resolved','unresolvable')),
            resolved_by TEXT NULL,
            resolved_utc TEXT NULL
        );

        CREATE TABLE MemoryEntities (
            entity_id TEXT PRIMARY KEY,
            scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
            canonical_name TEXT NOT NULL,
            entity_kind TEXT NOT NULL,
            aliases_json TEXT NULL
        );

        CREATE TABLE MemoryItemEntities (
            memory_id TEXT NOT NULL REFERENCES MemoryItems(memory_id) ON DELETE CASCADE,
            entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
            PRIMARY KEY (memory_id, entity_id)
        );

        CREATE TABLE TaskExperiences (
            experience_id TEXT PRIMARY KEY,
            task_id TEXT NOT NULL,
            session_id TEXT NULL,
            scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
            objective TEXT NOT NULL,
            objective_hash TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            started_utc TEXT NULL,
            completed_utc TEXT NULL,
            outcome TEXT NOT NULL CHECK (outcome IN
                ('succeeded','failed','canceled','interrupted','partial')),
            execution_summary TEXT NULL,
            outcome_summary TEXT NULL,
            decision_summary TEXT NULL,
            importance INTEGER NOT NULL DEFAULT 0,
            sensitivity TEXT NOT NULL CHECK (sensitivity IN ('normal','personal','sensitive')),
            retention_class TEXT NOT NULL DEFAULT 'long',
            status TEXT NOT NULL CHECK (status IN ('active','archived','redacted','deleted')),
            source_trust TEXT NOT NULL,
            policy_version TEXT NOT NULL,
            last_verified_utc TEXT NULL,
            content_hash TEXT NOT NULL,
            derived_stale INTEGER NOT NULL DEFAULT 0
        );
        CREATE UNIQUE INDEX UX_TaskExperiences_Task ON TaskExperiences(task_id);
        CREATE INDEX IX_TaskExperiences_ObjectiveHash ON TaskExperiences(objective_hash);
        CREATE INDEX IX_TaskExperiences_ScopeCreated ON TaskExperiences(scope_id, created_utc);

        CREATE TABLE ExperienceDecisions (
            decision_id TEXT PRIMARY KEY,
            experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
            summary TEXT NOT NULL,
            rationale TEXT NULL,
            decided_utc TEXT NOT NULL
        );

        CREATE TABLE ExperienceEntities (
            experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
            entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
            PRIMARY KEY (experience_id, entity_id)
        );

        CREATE TABLE Artifacts (
            artifact_id TEXT PRIMARY KEY,
            display_name TEXT NOT NULL,
            original_filename TEXT NULL,
            mime_type TEXT NULL,
            canonical_uri TEXT NULL,
            uri_kind TEXT NOT NULL CHECK (uri_kind IN ('path','uri','virtual')),
            size_bytes INTEGER NULL,
            content_hash TEXT NULL,
            hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
            created_utc TEXT NOT NULL,
            modified_utc TEXT NULL,
            producing_task_id TEXT NULL,
            producing_experience_id TEXT NULL,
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
            summary TEXT NULL,
            derived_stale INTEGER NOT NULL DEFAULT 0,
            extracted_text_state TEXT NOT NULL DEFAULT 'none' CHECK (extracted_text_state IN
                ('none','pending','available','failed','not_permitted')),
            source_trust TEXT NOT NULL
        );
        CREATE INDEX IX_Artifacts_Scope ON Artifacts(scope_id, status);
        CREATE INDEX IX_Artifacts_Hash ON Artifacts(content_hash);
        CREATE INDEX IX_Artifacts_ProducingTask ON Artifacts(producing_task_id);

        CREATE TABLE ExperienceArtifacts (
            experience_id TEXT NOT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
            artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE RESTRICT,
            role TEXT NOT NULL CHECK (role IN ('produced','referenced','modified')),
            PRIMARY KEY (experience_id, artifact_id, role)
        );

        CREATE TABLE ArtifactLocations (
            location_id TEXT PRIMARY KEY,
            artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
            canonical_uri TEXT NOT NULL,
            uri_kind TEXT NOT NULL,
            state TEXT NOT NULL,
            first_seen_utc TEXT NOT NULL,
            last_seen_utc TEXT NULL
        );

        CREATE TABLE ArtifactText (
            artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
            extractor_id TEXT NOT NULL,
            content TEXT NOT NULL,
            text_hash TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            PRIMARY KEY (artifact_id, extractor_id)
        );

        CREATE TABLE ArtifactEntities (
            artifact_id TEXT NOT NULL REFERENCES Artifacts(artifact_id) ON DELETE CASCADE,
            entity_id TEXT NOT NULL REFERENCES MemoryEntities(entity_id) ON DELETE CASCADE,
            PRIMARY KEY (artifact_id, entity_id)
        );

        CREATE TABLE ArtifactTombstones (
            tombstone_id TEXT PRIMARY KEY,
            operation_id TEXT NOT NULL,
            artifact_id TEXT NOT NULL,
            scope_id TEXT NOT NULL,
            content_hash TEXT NULL,
            hash_algorithm TEXT NOT NULL DEFAULT 'sha256',
            deletion_kind TEXT NOT NULL CHECK (deletion_kind IN
                ('metadata_redacted','metadata_deleted','text_deleted','physical_delete')),
            reason_code TEXT NOT NULL,
            deleted_by TEXT NOT NULL,
            deleted_utc TEXT NOT NULL,
            physical_file_action TEXT NOT NULL CHECK (physical_file_action IN
                ('none','requested','completed')),
            source_task_id TEXT NULL,
            detail_json TEXT NULL
        );
        CREATE UNIQUE INDEX UX_ArtifactTombstones_Operation ON ArtifactTombstones(operation_id);
        CREATE INDEX IX_ArtifactTombstones_Artifact ON ArtifactTombstones(artifact_id, deleted_utc);

        CREATE TABLE ApprovalRequests (
            approval_id TEXT PRIMARY KEY,
            task_id TEXT NOT NULL,
            step_id TEXT NULL,
            capability_id TEXT NOT NULL,
            capability_version TEXT NOT NULL,
            argument_hash TEXT NOT NULL,
            risk TEXT NOT NULL,
            scope_hash TEXT NOT NULL,
            requested_summary TEXT NOT NULL,
            policy_version TEXT NOT NULL,
            requested_utc TEXT NOT NULL,
            expires_utc TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN
                ('pending','approved','denied','expired','revoked','consumed')),
            decided_utc TEXT NULL,
            decided_by TEXT NULL,
            decision_reason TEXT NULL,
            consumed_utc TEXT NULL,
            nonce TEXT NOT NULL
        );
        CREATE INDEX IX_ApprovalRequests_State ON ApprovalRequests(state, expires_utc);

        CREATE TABLE ScopeGrants (
            grant_id TEXT PRIMARY KEY,
            granted_by TEXT NOT NULL,
            scope_kind TEXT NOT NULL CHECK (scope_kind IN
                ('filesystem','process','network','ui','device','account','model')),
            operations TEXT NOT NULL,
            targets_json TEXT NOT NULL,
            constraints_json TEXT NULL,
            created_utc TEXT NOT NULL,
            expires_utc TEXT NOT NULL,
            max_uses INTEGER NULL,
            used_count INTEGER NOT NULL DEFAULT 0,
            state TEXT NOT NULL CHECK (state IN ('active','revoked','expired','exhausted')),
            audit_reason TEXT NOT NULL
        );

        CREATE TABLE EventSubscriptions (
            subscription_id TEXT PRIMARY KEY,
            source_kind TEXT NOT NULL,
            conditions_json TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('active','paused','disabled','expired')),
            quiet_hours_json TEXT NULL,
            limits_json TEXT NULL,
            created_utc TEXT NOT NULL,
            expires_utc TEXT NULL,
            last_run_utc TEXT NULL
        );

        CREATE TABLE EventOccurrences (
            event_id TEXT PRIMARY KEY,
            subscription_id TEXT NOT NULL REFERENCES EventSubscriptions(subscription_id)
                ON DELETE CASCADE,
            source_event_key TEXT NOT NULL,
            dedup_key TEXT NOT NULL,
            occurred_utc TEXT NOT NULL,
            received_utc TEXT NOT NULL,
            trust TEXT NOT NULL,
            schema_version TEXT NOT NULL,
            payload_json TEXT NOT NULL,
            correlation_id TEXT NULL
        );
        CREATE UNIQUE INDEX UX_EventOccurrences_Dedup
            ON EventOccurrences(subscription_id, dedup_key);

        CREATE TABLE EventContextLinks (
            link_id TEXT PRIMARY KEY,
            event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id) ON DELETE CASCADE,
            target_kind TEXT NOT NULL,
            target_id TEXT NOT NULL,
            reason_code TEXT NOT NULL
        );

        CREATE TABLE Notifications (
            notification_id TEXT PRIMARY KEY,
            event_id TEXT NOT NULL REFERENCES EventOccurrences(event_id) ON DELETE CASCADE,
            state TEXT NOT NULL,
            created_utc TEXT NOT NULL,
            delivered_utc TEXT NULL,
            suppressed_reason TEXT NULL
        );

        CREATE TABLE FollowUps (
            follow_up_id TEXT PRIMARY KEY,
            experience_id TEXT NULL REFERENCES TaskExperiences(experience_id) ON DELETE CASCADE,
            source_kind TEXT NOT NULL CHECK (source_kind IN ('experience','event','obligation','user')),
            source_ref TEXT NULL,
            scope_id TEXT NOT NULL REFERENCES MemoryScopes(scope_id) ON DELETE RESTRICT,
            text TEXT NOT NULL,
            due_utc TEXT NULL,
            priority TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN
                ('open','suggested','accepted','dismissed','completed','expired')),
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL,
            decided_by TEXT NULL
        );

        CREATE TABLE ContextManifests (
            manifest_id TEXT PRIMARY KEY,
            task_id TEXT NULL,
            created_utc TEXT NOT NULL,
            budget_json TEXT NOT NULL,
            sections_json TEXT NOT NULL,
            contains_deleted_refs INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE Embeddings (
            embedding_id TEXT PRIMARY KEY,
            owner_kind TEXT NOT NULL CHECK (owner_kind IN ('memory','experience','artifact','artifact_text')),
            owner_id TEXT NOT NULL,
            model_id TEXT NOT NULL,
            dimension INTEGER NOT NULL,
            vector BLOB NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IX_Embeddings_Owner ON Embeddings(owner_kind, owner_id);
        """;

    private const string Fts5Sql = """
        CREATE VIRTUAL TABLE SearchIndex USING fts5(
            owner_kind UNINDEXED,
            owner_id UNINDEXED,
            body,
            tokenize = 'unicode61'
        );
        """;

    private const string SearchTermsFallbackSql = """
        CREATE TABLE SearchTerms (
            owner_kind TEXT NOT NULL,
            owner_id TEXT NOT NULL,
            term TEXT NOT NULL,
            PRIMARY KEY (owner_kind, owner_id, term)
        ) WITHOUT ROWID;
        CREATE INDEX IX_SearchTerms_Term ON SearchTerms(term);
        """;

    /// <summary>
    /// SHA-256 over the immutable schema definition. It is stored in <c>SchemaMigrations</c> so a
    /// future reviewer can detect accidental edits to the v2 migration.
    /// </summary>
    public static string Checksum { get; } = ComputeChecksum();

    public static async Task<bool> IsFts5AvailableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var probe = connection.CreateCommand();
            probe.CommandText = """
                CREATE VIRTUAL TABLE temp.__rio_fts5_probe USING fts5(value);
                DROP TABLE temp.__rio_fts5_probe;
                """;
            await probe.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqliteException)
        {
            try
            {
                await using var cleanup = connection.CreateCommand();
                cleanup.CommandText = "DROP TABLE IF EXISTS temp.__rio_fts5_probe;";
                await cleanup.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                // The probe table may not exist; nothing else to clean up.
            }

            return false;
        }
    }

    public static async Task ApplyV1ToV2Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        bool ftsAvailable,
        MigrationInterruptionHook? interruptionHook,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, RebuildTasksSql, cancellationToken).ConfigureAwait(false);
        if (interruptionHook is not null)
        {
            await interruptionHook(MigrationStage.DuringTasksRebuild, cancellationToken).ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction, AuditEventsSql, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateTablesSql, cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            ftsAvailable ? Fts5Sql : SearchTermsFallbackSql, cancellationToken).ConfigureAwait(false);
    }

    public static async Task RecordMigrationAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        int fromVersion,
        string? backupRef,
        IClock clock,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO SchemaMigrations(
                migration_id, from_version, to_version, applied_utc, backup_ref, checksum)
            VALUES ($id, $from, $to, $applied, $backup, $checksum);
            """;
        command.Parameters.AddWithValue("$id", MigrationId);
        command.Parameters.AddWithValue("$from", fromVersion);
        command.Parameters.AddWithValue("$to", Version);
        command.Parameters.AddWithValue("$applied", clock.UtcNow.ToUniversalTime().ToString("O"));
        command.Parameters.AddWithValue("$backup", (object?)backupRef ?? DBNull.Value);
        command.Parameters.AddWithValue("$checksum", Checksum);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string ComputeChecksum()
    {
        var definition = string.Concat(RebuildTasksSql, AuditEventsSql, CreateTablesSql, Fts5Sql, SearchTermsFallbackSql);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(definition)));
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
