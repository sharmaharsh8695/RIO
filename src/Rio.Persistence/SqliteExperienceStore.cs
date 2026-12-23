using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Core;
using Rio.Experience;

namespace Rio.Persistence;

/// <summary>
/// Durable M1b experience store over the immutable Phase 4 v2 schema. Creation, child rows and
/// audit events share one immediate transaction; deletion removes experience-owned rows and marks
/// derived memory source-deleted in one transaction while preserving independently retained
/// artifacts and memory. No operation writes experience content or credentials to logs or audit
/// details.
/// </summary>
public sealed class SqliteExperienceStore(
    SqliteDatabase database,
    IClock clock,
    IIdGenerator ids) : IExperienceStore
{
    private readonly ContinuationTokenProtector continuationTokens = new();

    private const string SearchTokenTag = "rio.experience.search.v1";
    private const string DecisionTokenTag = "rio.experience.decisions.v1";
    private const string ChildFollowUpTokenTag = "rio.experience.followups.v1";
    private const string EntityTokenTag = "rio.experience.entities.v1";
    private const string ArtifactTokenTag = "rio.experience.artifacts.v1";
    private const string FollowUpListTokenTag = "rio.followup.list.v1";
    private const string CorrectionEventType = "experience.corrected";
    private const string CorrectionConflictEventType = "experience.correct_conflict";
    private const string FollowUpUpdatedEventType = "followup.updated";
    private const string FollowUpUpdateConflictEventType = "followup.update_conflict";

    private const string ExperienceColumns = """
        experience_id, task_id, session_id, scope_id, objective, objective_hash, created_utc,
        started_utc, completed_utc, outcome, execution_summary, outcome_summary, decision_summary,
        importance, sensitivity, retention_class, status, source_trust, policy_version,
        last_verified_utc, content_hash, derived_stale
        """;

    private const string SearchProjection = """
        experience_id, task_id, session_id, scope_id, objective, objective_hash, outcome, status,
        created_utc, completed_utc, importance, sensitivity, content_hash
        """;

    public async Task<TaskExperience> RecordAsync(
        ExperienceDraft draft,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateDraft(draft);
        var objectiveHash = draft.ObjectiveHash ?? ExperiencePolicy.Hash(draft.Objective);
        var contentHash = ComputeContentHash(draft);

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await RequireScopeAsync(connection, transaction, draft.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        var now = clock.UtcNow;

        var existing = await FindTaskIdentityAsync(connection, transaction, draft.TaskId,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.ScopeId, draft.ScopeId, StringComparison.Ordinal))
            {
                throw new ExperienceNotFoundException(
                    "The task identity already exists outside the requested scope.");
            }

            // The scrubbed deleted row keeps the unique task_id identity so a deleted task cannot
            // be silently recreated. Reject before writing any retry or mismatch diagnostic.
            if (string.Equals(existing.Status, ExperiencePolicy.ToWire(ExperienceStatus.Deleted),
                    StringComparison.Ordinal))
            {
                throw new ExperienceDeletedException(
                    "The task experience was deleted and cannot be recreated.");
            }

            if (!string.Equals(existing.ObjectiveHash, objectiveHash, StringComparison.Ordinal))
            {
                await InsertAuditAsync(connection, transaction, "experience.identity_mismatch",
                    draft.TaskId,
                    $"experience.identity_mismatch:{draft.TaskId}:{objectiveHash}",
                    new
                    {
                        expectedObjectiveHash = existing.ObjectiveHash,
                        observedObjectiveHash = objectiveHash,
                        timestamp = ExperiencePolicy.Format(now)
                    }, now, cancellationToken).ConfigureAwait(false);
            }

            await InsertAuditAsync(connection, transaction, "experience.creation_retry",
                draft.TaskId,
                $"experience.creation_retry:{draft.AttemptId}",
                new
                {
                    taskId = draft.TaskId,
                    experienceId = existing.ExperienceId,
                    attemptId = draft.AttemptId,
                    timestamp = ExperiencePolicy.Format(now)
                }, now, cancellationToken).ConfigureAwait(false);

            var existingRecord = await LoadExperienceAsync(connection, transaction,
                existing.ExperienceId, draft.ScopeId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The existing experience could not be loaded.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return existingRecord;
        }

        // Relationships must point at already-registered same-scope rows. Missing or cross-scope
        // references abort creation; this path never creates entities or artifacts.
        foreach (var entityId in draft.EntityIds ?? [])
        {
            await RequireEntityAsync(connection, transaction, entityId, draft.ScopeId,
                cancellationToken).ConfigureAwait(false);
        }

        foreach (var artifact in draft.Artifacts ?? [])
        {
            await RequireArtifactAsync(connection, transaction, artifact.ArtifactId, draft.ScopeId,
                cancellationToken).ConfigureAwait(false);
        }

        var experienceId = ids.NewId();
        await ExecuteAsync(connection, transaction, """
            INSERT INTO TaskExperiences(
                experience_id, task_id, session_id, scope_id, objective, objective_hash,
                created_utc, started_utc, completed_utc, outcome, execution_summary,
                outcome_summary, decision_summary, importance, sensitivity, retention_class,
                status, source_trust, policy_version, last_verified_utc, content_hash,
                derived_stale)
            VALUES (
                $id, $task, $session, $scope, $objective, $objectiveHash,
                $created, $started, $completed, $outcome, $executionSummary,
                $outcomeSummary, $decisionSummary, $importance, $sensitivity, $retention,
                $status, $sourceTrust, $policy, $lastVerified, $contentHash,
                $derivedStale);
            """, cancellationToken,
            ("$id", experienceId), ("$task", draft.TaskId), ("$session", draft.SessionId),
            ("$scope", draft.ScopeId), ("$objective", draft.Objective),
            ("$objectiveHash", objectiveHash), ("$created", ExperiencePolicy.Format(now)),
            ("$started", NullableDate(draft.StartedUtc)),
            ("$completed", NullableDate(draft.CompletedUtc)),
            ("$outcome", ExperiencePolicy.ToWire(draft.Outcome)),
            ("$executionSummary", draft.ExecutionSummary),
            ("$outcomeSummary", draft.OutcomeSummary),
            ("$decisionSummary", draft.DecisionSummary),
            ("$importance", draft.Importance),
            ("$sensitivity", ExperiencePolicy.ToWire(draft.Sensitivity)),
            ("$retention", ExperiencePolicy.ToWire(draft.RetentionClass)),
            ("$status", ExperiencePolicy.ToWire(ExperienceStatus.Active)),
            ("$sourceTrust", ExperiencePolicy.ToWire(draft.SourceTrust)),
            ("$policy", draft.PolicyVersion),
            ("$lastVerified", NullableDate(draft.LastVerifiedUtc)),
            ("$contentHash", contentHash), ("$derivedStale", draft.DerivedStale ? 1 : 0))
            .ConfigureAwait(false);

        foreach (var decision in draft.Decisions ?? [])
        {
            await InsertDecisionAsync(connection, transaction, ids.NewId(), experienceId,
                decision, now, cancellationToken).ConfigureAwait(false);
        }

        foreach (var followUp in draft.FollowUps ?? [])
        {
            await InsertFollowUpAsync(connection, transaction, ids.NewId(), experienceId,
                followUp, now, cancellationToken).ConfigureAwait(false);
        }

        foreach (var entityId in draft.EntityIds ?? [])
        {
            await ExecuteAsync(connection, transaction, """
                INSERT OR IGNORE INTO ExperienceEntities(experience_id, entity_id)
                VALUES ($experience, $entity);
                """, cancellationToken, ("$experience", experienceId), ("$entity", entityId))
                .ConfigureAwait(false);
        }

        foreach (var artifact in draft.Artifacts ?? [])
        {
            await ExecuteAsync(connection, transaction, """
                INSERT OR IGNORE INTO ExperienceArtifacts(experience_id, artifact_id, role)
                VALUES ($experience, $artifact, $role);
                """, cancellationToken, ("$experience", experienceId),
                ("$artifact", artifact.ArtifactId),
                ("$role", ExperiencePolicy.ToWire(artifact.Role))).ConfigureAwait(false);
        }

        // Deterministic logical identity: exactly one experience.created event per task.
        await InsertAuditAsync(connection, transaction, "experience.created", draft.TaskId,
            $"experience.created:{draft.TaskId}", new
            {
                experienceId,
                taskId = draft.TaskId,
                scopeId = draft.ScopeId,
                outcome = ExperiencePolicy.ToWire(draft.Outcome),
                objectiveHash,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, "experience.creation_attempt",
            draft.TaskId,
            $"experience.creation_attempt:{draft.AttemptId}", new
            {
                taskId = draft.TaskId,
                experienceId,
                attemptId = draft.AttemptId,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);

        var created = await LoadExperienceAsync(connection, transaction, experienceId,
            draft.ScopeId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The new experience could not be loaded.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return created;
    }

    public async Task<TaskExperience?> FindByTaskAsync(
        string taskId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateTaskId(taskId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var experienceId = await ScalarAsync(connection, transaction, """
            SELECT experience_id FROM TaskExperiences
            WHERE task_id=$task AND scope_id=$scope AND status<>'deleted'
            LIMIT 1;
            """, cancellationToken, ("$task", taskId), ("$scope", scopeId)).ConfigureAwait(false);
        if (experienceId is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var result = await LoadExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<TaskExperience?> GetAsync(
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateExperienceId(experienceId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var result = await LoadExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<IReadOnlyList<TaskExperience>> FindSimilarAsync(
        string objectiveHash,
        string scopeId,
        int limit,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateFindSimilar(objectiveHash, scopeId, limit);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var baseRecords = new List<TaskExperience>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {ExperienceColumns} FROM TaskExperiences
                WHERE scope_id=$scope AND objective_hash=$hash AND status<>'deleted'
                ORDER BY created_utc DESC, experience_id DESC
                LIMIT $limit;
                """;
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$hash", objectiveHash);
            command.Parameters.AddWithValue("$limit", limit);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                baseRecords.Add(ReadExperience(reader));
            }
        }

        var results = new List<TaskExperience>(baseRecords.Count);
        foreach (var record in baseRecords)
        {
            results.Add(await PopulateRelatedAsync(connection, transaction, record,
                cancellationToken).ConfigureAwait(false));
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return results;
    }

    public async Task<ExperienceDecision> AddDecisionAsync(
        string experienceId,
        string scopeId,
        DecisionDraft draft,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateExperienceId(experienceId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        ExperiencePolicy.ValidateDecisionDraft(draft);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false);
        var now = clock.UtcNow;
        var decisionId = ids.NewId();
        await InsertDecisionAsync(connection, transaction, decisionId, experienceId, draft, now,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceDecision
        {
            DecisionId = decisionId,
            ExperienceId = experienceId,
            Summary = draft.Summary,
            Rationale = draft.Rationale,
            DecidedUtc = now
        };
    }

    public async Task<FollowUp> AddFollowUpAsync(
        string experienceId,
        string scopeId,
        FollowUpDraft draft,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateExperienceId(experienceId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        ExperiencePolicy.ValidateFollowUpDraft(draft);
        if (!string.Equals(draft.ScopeId, scopeId, StringComparison.Ordinal))
        {
            throw new ExperienceValidationException(
                "A follow-up owned by the experience must use the experience scope.");
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false);
        var now = clock.UtcNow;
        var followUpId = ids.NewId();
        await InsertFollowUpAsync(connection, transaction, followUpId, experienceId, draft, now,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new FollowUp
        {
            FollowUpId = followUpId,
            ExperienceId = experienceId,
            SourceKind = draft.SourceKind,
            SourceRef = draft.SourceRef,
            ScopeId = scopeId,
            Text = draft.Text,
            DueUtc = draft.DueUtc,
            Priority = draft.Priority,
            State = draft.State,
            CreatedUtc = now,
            UpdatedUtc = now,
            DecidedBy = draft.DecidedBy
        };
    }

    public Task<ExperiencePage> SearchAsync(
        ExperienceQuery query,
        CancellationToken cancellationToken) =>
        SearchBoundedAsync(query, static (candidates, _) => candidates.Count, cancellationToken);

    public async Task<ExperiencePage> SearchBoundedAsync(
        ExperienceQuery query,
        PageItemSelector<ExperienceHit> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateQuery(query);
        var filterFingerprint = ComputeFilterFingerprint(query);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, query.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        var binding = ComputeBindingFingerprint(SearchTokenTag, query.ScopeId, filterFingerprint);
        var offset = DecodeCompactToken(query.ContinuationToken, SearchTokenTag, binding);

        var sql = new StringBuilder($"""
            SELECT {SearchProjection} FROM TaskExperiences
            WHERE scope_id=$scope AND status<>'deleted'
            """);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$scope", query.ScopeId);
        if (query.Outcome is { } outcome)
        {
            sql.Append(" AND outcome=$outcome");
            command.Parameters.AddWithValue("$outcome", ExperiencePolicy.ToWire(outcome));
        }

        if (query.EntityId is not null)
        {
            sql.Append("""
                 AND EXISTS (
                    SELECT 1 FROM ExperienceEntities ee
                    JOIN MemoryEntities me ON me.entity_id=ee.entity_id
                    WHERE ee.experience_id=TaskExperiences.experience_id
                      AND ee.entity_id=$entity AND me.scope_id=$scope)
                """);
            command.Parameters.AddWithValue("$entity", query.EntityId);
        }

        if (query.CreatedFromUtc is { } from)
        {
            sql.Append(" AND created_utc>=$from");
            command.Parameters.AddWithValue("$from", ExperiencePolicy.Format(from));
        }

        if (query.CreatedToUtc is { } to)
        {
            sql.Append(" AND created_utc<=$to");
            command.Parameters.AddWithValue("$to", ExperiencePolicy.Format(to));
        }

        sql.Append("""
             ORDER BY created_utc DESC, experience_id DESC
             LIMIT $limit OFFSET $offset;
            """);
        command.Parameters.AddWithValue("$limit", query.Limit + 1);
        command.Parameters.AddWithValue("$offset", offset);
        command.CommandText = sql.ToString();

        var hits = new List<ExperienceHit>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                hits.Add(ReadHit(reader));
            }
        }

        var fetchedCount = hits.Count;
        var candidates = fetchedCount > query.Limit
            ? hits.Take(query.Limit).ToArray()
            : hits.ToArray();
        string? TokenFor(int count) => fetchedCount > count
            ? EncodeCompactToken(SearchTokenTag, binding, checked(offset + count))
            : null;
        var selected = selectCount(candidates, TokenFor);
        if (selected < 0 || selected > candidates.Length)
        {
            throw new InvalidOperationException("Page selection returned an invalid item count.");
        }

        IReadOnlyList<ExperienceHit> items = selected == candidates.Length
            ? candidates
            : candidates.Take(selected).ToArray();
        var continuation = TokenFor(selected);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperiencePage(items, continuation);
    }

    public async Task<TaskExperience?> GetBaseAsync(
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateExperienceId(experienceId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var result = await LoadBaseExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public async Task<ExperienceDecisionPage> GetDecisionPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceDecision> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateExperienceGet(scopeId, experienceId, limit, continuationToken);
        var binding = ComputeBindingFingerprint(DecisionTokenTag, scopeId, experienceId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeCompactToken(continuationToken, DecisionTokenTag, binding);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId, cancellationToken)
            .ConfigureAwait(false);

        var rows = new List<ExperienceDecision>(limit + 1);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT d.decision_id, d.experience_id, d.summary, d.rationale, d.decided_utc
                FROM ExperienceDecisions d
                JOIN TaskExperiences e ON e.experience_id=d.experience_id
                WHERE d.experience_id=$id AND e.scope_id=$scope AND e.status<>'deleted'
                ORDER BY d.decided_utc, d.decision_id
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$id", experienceId);
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$limit", limit + 1);
            command.Parameters.AddWithValue("$offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new ExperienceDecision
                {
                    DecisionId = reader.GetString(0),
                    ExperienceId = reader.GetString(1),
                    Summary = reader.GetString(2),
                    Rationale = reader.IsDBNull(3) ? null : reader.GetString(3),
                    DecidedUtc = ExperiencePolicy.Parse(reader.GetString(4))
                });
            }
        }

        var fetchedCount = rows.Count;
        var candidates = fetchedCount > limit ? rows.Take(limit).ToArray() : rows.ToArray();
        var (items, token) = ApplyPageSelection(candidates, fetchedCount, offset, DecisionTokenTag,
            binding, selectCount);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceDecisionPage(items, token);
    }

    public async Task<ExperienceFollowUpPage> GetFollowUpPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<FollowUp> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateExperienceGet(scopeId, experienceId, limit, continuationToken);
        var binding = ComputeBindingFingerprint(ChildFollowUpTokenTag, scopeId, experienceId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeCompactToken(continuationToken, ChildFollowUpTokenTag, binding);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId, cancellationToken)
            .ConfigureAwait(false);

        var rows = new List<FollowUp>(limit + 1);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT f.follow_up_id, f.experience_id, f.source_kind, f.source_ref, f.scope_id,
                       f.text, f.due_utc, f.priority, f.state, f.created_utc, f.updated_utc,
                       f.decided_by
                FROM FollowUps f
                JOIN TaskExperiences e ON e.experience_id=f.experience_id
                WHERE f.experience_id=$id AND f.scope_id=$scope AND e.scope_id=$scope
                  AND e.status<>'deleted'
                ORDER BY f.created_utc, f.follow_up_id
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$id", experienceId);
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$limit", limit + 1);
            command.Parameters.AddWithValue("$offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(ReadFollowUp(reader));
            }
        }

        var fetchedCount = rows.Count;
        var candidates = fetchedCount > limit ? rows.Take(limit).ToArray() : rows.ToArray();
        var (items, token) = ApplyPageSelection(candidates, fetchedCount, offset,
            ChildFollowUpTokenTag, binding, selectCount);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceFollowUpPage(items, token);
    }

    public async Task<ExperienceEntityLinkPage> GetEntityLinkPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceEntityLink> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateExperienceGet(scopeId, experienceId, limit, continuationToken);
        var binding = ComputeBindingFingerprint(EntityTokenTag, scopeId, experienceId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeCompactToken(continuationToken, EntityTokenTag, binding);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId, cancellationToken)
            .ConfigureAwait(false);

        var rows = new List<ExperienceEntityLink>(limit + 1);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ee.experience_id, ee.entity_id
                FROM ExperienceEntities ee
                JOIN TaskExperiences e ON e.experience_id=ee.experience_id
                JOIN MemoryEntities me ON me.entity_id=ee.entity_id
                WHERE ee.experience_id=$id AND e.scope_id=$scope AND me.scope_id=$scope
                  AND e.status<>'deleted'
                ORDER BY ee.entity_id
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$id", experienceId);
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$limit", limit + 1);
            command.Parameters.AddWithValue("$offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new ExperienceEntityLink
                {
                    ExperienceId = reader.GetString(0),
                    EntityId = reader.GetString(1)
                });
            }
        }

        var fetchedCount = rows.Count;
        var candidates = fetchedCount > limit ? rows.Take(limit).ToArray() : rows.ToArray();
        var (items, token) = ApplyPageSelection(candidates, fetchedCount, offset, EntityTokenTag,
            binding, selectCount);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceEntityLinkPage(items, token);
    }

    public async Task<ExperienceArtifactLinkPage> GetArtifactLinkPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceArtifactLink> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateExperienceGet(scopeId, experienceId, limit, continuationToken);
        var binding = ComputeBindingFingerprint(ArtifactTokenTag, scopeId, experienceId);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeCompactToken(continuationToken, ArtifactTokenTag, binding);
        await RequireExperienceAsync(connection, transaction, experienceId, scopeId, cancellationToken)
            .ConfigureAwait(false);

        var rows = new List<ExperienceArtifactLink>(limit + 1);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ea.experience_id, ea.artifact_id, ea.role
                FROM ExperienceArtifacts ea
                JOIN TaskExperiences e ON e.experience_id=ea.experience_id
                JOIN Artifacts a ON a.artifact_id=ea.artifact_id
                WHERE ea.experience_id=$id AND e.scope_id=$scope AND a.scope_id=$scope
                  AND e.status<>'deleted'
                ORDER BY ea.artifact_id, ea.role
                LIMIT $limit OFFSET $offset;
                """;
            command.Parameters.AddWithValue("$id", experienceId);
            command.Parameters.AddWithValue("$scope", scopeId);
            command.Parameters.AddWithValue("$limit", limit + 1);
            command.Parameters.AddWithValue("$offset", offset);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(new ExperienceArtifactLink
                {
                    ExperienceId = reader.GetString(0),
                    ArtifactId = reader.GetString(1),
                    Role = ParseEnum<ExperienceArtifactRole>(reader.GetString(2))
                });
            }
        }

        var fetchedCount = rows.Count;
        var candidates = fetchedCount > limit ? rows.Take(limit).ToArray() : rows.ToArray();
        var (items, token) = ApplyPageSelection(candidates, fetchedCount, offset, ArtifactTokenTag,
            binding, selectCount);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceArtifactLinkPage(items, token);
    }

    public async Task<FollowUpPage> ListFollowUpsAsync(
        FollowUpQuery query,
        PageItemSelector<FollowUp> selectCount,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selectCount);
        ExperiencePolicy.ValidateFollowUpQuery(query);
        var filterFingerprint = ComputeFollowUpFilterFingerprint(query);
        var binding = ComputeBindingFingerprint(FollowUpListTokenTag, query.ScopeId, filterFingerprint);
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await RequireScopeAsync(connection, transaction, query.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        var offset = DecodeCompactToken(query.ContinuationToken, FollowUpListTokenTag, binding);
        if (query.ExperienceId is not null)
        {
            await RequireExperienceAsync(connection, transaction, query.ExperienceId, query.ScopeId,
                cancellationToken).ConfigureAwait(false);
        }

        var sql = new StringBuilder("""
            SELECT f.follow_up_id, f.experience_id, f.source_kind, f.source_ref, f.scope_id,
                   f.text, f.due_utc, f.priority, f.state, f.created_utc, f.updated_utc,
                   f.decided_by
            FROM FollowUps f
            WHERE f.scope_id=$scope
              AND (f.experience_id IS NULL OR EXISTS (
                    SELECT 1 FROM TaskExperiences e
                    WHERE e.experience_id=f.experience_id AND e.scope_id=$scope
                      AND e.status<>'deleted'))
            """);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$scope", query.ScopeId);
        if (query.ExperienceId is not null)
        {
            sql.Append(" AND f.experience_id=$experience");
            command.Parameters.AddWithValue("$experience", query.ExperienceId);
        }

        if (query.State is { } state)
        {
            sql.Append(" AND f.state=$state");
            command.Parameters.AddWithValue("$state", ExperiencePolicy.ToWire(state));
        }

        if (query.SourceKind is { } sourceKind)
        {
            sql.Append(" AND f.source_kind=$sourceKind");
            command.Parameters.AddWithValue("$sourceKind", ExperiencePolicy.ToWire(sourceKind));
        }

        sql.Append("""
             ORDER BY f.created_utc DESC, f.follow_up_id DESC
             LIMIT $limit OFFSET $offset;
            """);
        command.Parameters.AddWithValue("$limit", query.Limit + 1);
        command.Parameters.AddWithValue("$offset", offset);
        command.CommandText = sql.ToString();

        var rows = new List<FollowUp>(query.Limit + 1);
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(ReadFollowUp(reader));
            }
        }

        var fetchedCount = rows.Count;
        var candidates = fetchedCount > query.Limit
            ? rows.Take(query.Limit).ToArray()
            : rows.ToArray();
        var (items, token) = ApplyPageSelection(candidates, fetchedCount, offset,
            FollowUpListTokenTag, binding, selectCount);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new FollowUpPage(items, token);
    }

    public async Task<ExperienceCorrectionResult> CorrectAsync(
        string experienceId,
        string scopeId,
        string operationId,
        string expectedContentHash,
        string reasonCode,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateCorrection(scopeId, experienceId, operationId,
            expectedContentHash, reasonCode, executionSummary, outcomeSummary, decisionSummary);
        var requestFingerprint = ComputeCorrectionFingerprint(operationId, experienceId, scopeId,
            expectedContentHash, reasonCode, executionSummary, outcomeSummary, decisionSummary);
        var eventKey = $"{CorrectionEventType}:{operationId}";

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);

        var priorType = await ScalarAsync(connection, transaction, """
            SELECT event_type FROM AuditEvents WHERE event_key=$key LIMIT 1;
            """, cancellationToken, ("$key", eventKey)).ConfigureAwait(false);
        if (priorType is not null)
        {
            if (!string.Equals(priorType, CorrectionEventType, StringComparison.Ordinal))
            {
                await AuditCorrectionConflictAsync(connection, transaction, operationId,
                    experienceId, scopeId, requestFingerprint, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new ExperienceOperationIdConflictException(
                    "operationId was already used for a different request.");
            }

            var priorDetails = await ScalarAsync(connection, transaction, """
                SELECT details_json FROM AuditEvents
                WHERE event_key=$key AND event_type=$type LIMIT 1;
                """, cancellationToken, ("$key", eventKey), ("$type", CorrectionEventType))
                .ConfigureAwait(false);
            if (priorDetails is null)
            {
                throw new InvalidOperationException("The stored experience correction audit is invalid.");
            }

            var prior = ParseCorrectionAudit(priorDetails);
            if (!string.Equals(prior.ScopeId, scopeId, StringComparison.Ordinal) ||
                !string.Equals(prior.ExperienceId, experienceId, StringComparison.Ordinal) ||
                !string.Equals(prior.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
            {
                await AuditCorrectionConflictAsync(connection, transaction, operationId,
                    experienceId, scopeId, requestFingerprint, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new ExperienceOperationIdConflictException(
                    "operationId was already used for a different request.");
            }

            var currentHash = await ScalarAsync(connection, transaction, """
                SELECT content_hash FROM TaskExperiences
                WHERE experience_id=$id AND scope_id=$scope AND status<>'deleted'
                LIMIT 1;
                """, cancellationToken, ("$id", experienceId), ("$scope", scopeId))
                .ConfigureAwait(false);
            if (!string.Equals(currentHash, prior.NewContentHash, StringComparison.Ordinal))
            {
                throw new ExperienceConflictException(
                    "Experience changed after the recorded correction.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new ExperienceCorrectionResult(prior.ExperienceId, prior.TaskId, prior.ScopeId,
                prior.NewContentHash, prior.ChangedFields);
        }

        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var record = await LoadBaseExperienceAsync(connection, transaction, experienceId, scopeId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new ExperienceNotFoundException("Experience was not found.");
        if (record.Status != ExperienceStatus.Active)
        {
            throw new ExperienceConflictException("Experience status does not allow correction.");
        }

        if (!string.Equals(record.ContentHash, expectedContentHash, StringComparison.Ordinal))
        {
            throw new ExperienceConflictException("Experience changed since it was read.");
        }

        var changedFields = new List<string>(3);
        if (!string.Equals(record.ExecutionSummary, executionSummary, StringComparison.Ordinal))
        {
            changedFields.Add("executionSummary");
        }

        if (!string.Equals(record.OutcomeSummary, outcomeSummary, StringComparison.Ordinal))
        {
            changedFields.Add("outcomeSummary");
        }

        if (!string.Equals(record.DecisionSummary, decisionSummary, StringComparison.Ordinal))
        {
            changedFields.Add("decisionSummary");
        }

        if (changedFields.Count == 0)
        {
            throw new ExperienceValidationException("Correction does not change any summary.");
        }

        changedFields.Sort(StringComparer.Ordinal);
        var newContentHash = ComputeContentHash(record.Objective, record.Outcome,
            executionSummary, outcomeSummary, decisionSummary);
        var now = clock.UtcNow;
        var affected = await ExecuteAsync(connection, transaction, """
            UPDATE TaskExperiences
            SET execution_summary=$execution, outcome_summary=$outcome, decision_summary=$decision,
                content_hash=$hash
            WHERE experience_id=$id AND scope_id=$scope AND status='active'
              AND content_hash=$expected;
            """, cancellationToken,
            ("$execution", executionSummary), ("$outcome", outcomeSummary),
            ("$decision", decisionSummary), ("$hash", newContentHash),
            ("$id", experienceId), ("$scope", scopeId), ("$expected", expectedContentHash))
            .ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException(
                "Experience correction did not update exactly one record.");
        }

        var auditInserted = await InsertAuditAsync(connection, transaction, CorrectionEventType,
            record.TaskId, eventKey, new
            {
                experienceId,
                taskId = record.TaskId,
                scopeId,
                oldContentHash = record.ContentHash,
                newContentHash,
                changedFields,
                reasonCode,
                operationId,
                requestFingerprint,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
        if (auditInserted != 1)
        {
            throw new InvalidOperationException("The experience correction audit event could not be recorded.");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceCorrectionResult(experienceId, record.TaskId, scopeId,
            newContentHash, changedFields.ToArray());
    }

    public async Task<FollowUp> UpdateFollowUpAsync(
        string scopeId,
        string followUpId,
        string operationId,
        string expectedVersion,
        string reasonCode,
        string text,
        DateTimeOffset? dueUtc,
        string priority,
        FollowUpState state,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateFollowUpUpdate(scopeId, followUpId, operationId, expectedVersion,
            reasonCode, text, priority, state);
        var requestFingerprint = ComputeFollowUpUpdateFingerprint(operationId, scopeId, followUpId,
            expectedVersion, reasonCode, text, dueUtc, priority, state);
        var eventKey = $"{FollowUpUpdatedEventType}:{operationId}";

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);

        var priorType = await ScalarAsync(connection, transaction, """
            SELECT event_type FROM AuditEvents WHERE event_key=$key LIMIT 1;
            """, cancellationToken, ("$key", eventKey)).ConfigureAwait(false);
        if (priorType is not null)
        {
            if (!string.Equals(priorType, FollowUpUpdatedEventType, StringComparison.Ordinal))
            {
                await AuditFollowUpConflictAsync(connection, transaction, operationId, followUpId,
                    scopeId, requestFingerprint, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new ExperienceOperationIdConflictException(
                    "operationId was already used for a different request.");
            }

            var priorDetails = await ScalarAsync(connection, transaction, """
                SELECT details_json FROM AuditEvents
                WHERE event_key=$key AND event_type=$type LIMIT 1;
                """, cancellationToken, ("$key", eventKey), ("$type", FollowUpUpdatedEventType))
                .ConfigureAwait(false);
            if (priorDetails is null)
            {
                throw new InvalidOperationException("The stored follow-up update audit is invalid.");
            }

            var prior = ParseFollowUpUpdateAudit(priorDetails);
            if (!string.Equals(prior.ScopeId, scopeId, StringComparison.Ordinal) ||
                !string.Equals(prior.FollowUpId, followUpId, StringComparison.Ordinal) ||
                !string.Equals(prior.RequestFingerprint, requestFingerprint, StringComparison.Ordinal))
            {
                await AuditFollowUpConflictAsync(connection, transaction, operationId, followUpId,
                    scopeId, requestFingerprint, cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                throw new ExperienceOperationIdConflictException(
                    "operationId was already used for a different request.");
            }

            var current = await LoadFollowUpForUpdateAsync(connection, transaction, followUpId,
                scopeId, cancellationToken).ConfigureAwait(false);
            if (current is null || !string.Equals(
                    ExperiencePolicy.ComputeFollowUpVersion(current), prior.NewVersion,
                    StringComparison.Ordinal))
            {
                throw new ExperienceConflictException(
                    "Follow-up changed after the recorded update.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return current;
        }

        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var row = await LoadFollowUpForUpdateAsync(connection, transaction, followUpId, scopeId,
            cancellationToken).ConfigureAwait(false)
            ?? throw new ExperienceNotFoundException("Follow-up was not found.");
        var currentVersion = ExperiencePolicy.ComputeFollowUpVersion(row);
        if (!string.Equals(currentVersion, expectedVersion, StringComparison.Ordinal))
        {
            throw new ExperienceConflictException("Follow-up changed since it was read.");
        }

        if (!ExperiencePolicy.IsAllowedFollowUpTransition(row.State, state))
        {
            throw new ExperienceConflictException("Follow-up state transition is not allowed.");
        }

        var dueChanged = !SameInstant(row.DueUtc, dueUtc);
        var editableChanged = !string.Equals(row.Text, text, StringComparison.Ordinal) ||
            dueChanged || !string.Equals(row.Priority, priority, StringComparison.Ordinal);
        if (state == row.State && !editableChanged)
        {
            throw new ExperienceValidationException(
                "Follow-up update does not change any editable field or state.");
        }

        var nextDecidedBy = state != row.State &&
            state is FollowUpState.Accepted or FollowUpState.Dismissed or FollowUpState.Completed
                ? "owner"
                : row.DecidedBy;
        var now = clock.UtcNow;
        var normalizedDue = dueUtc?.ToUniversalTime();
        var affected = await ExecuteAsync(connection, transaction, """
            UPDATE FollowUps
            SET text=$text, due_utc=$due, priority=$priority, state=$state,
                decided_by=$decided, updated_utc=$now
            WHERE follow_up_id=$id AND scope_id=$scope;
            """, cancellationToken,
            ("$text", text), ("$due", NullableDate(normalizedDue)), ("$priority", priority),
            ("$state", ExperiencePolicy.ToWire(state)), ("$decided", nextDecidedBy),
            ("$now", ExperiencePolicy.Format(now)), ("$id", followUpId), ("$scope", scopeId))
            .ConfigureAwait(false);
        if (affected != 1)
        {
            throw new InvalidOperationException("Follow-up update did not update exactly one record.");
        }

        var updated = row with
        {
            Text = text,
            DueUtc = normalizedDue,
            Priority = priority,
            State = state,
            UpdatedUtc = now,
            DecidedBy = nextDecidedBy
        };
        var newVersion = ExperiencePolicy.ComputeFollowUpVersion(updated);
        var changedFields = new List<string>(4);
        if (!string.Equals(row.Text, text, StringComparison.Ordinal))
        {
            changedFields.Add("text");
        }

        if (dueChanged)
        {
            changedFields.Add("dueUtc");
        }

        if (!string.Equals(row.Priority, priority, StringComparison.Ordinal))
        {
            changedFields.Add("priority");
        }

        if (row.State != state)
        {
            changedFields.Add("state");
        }

        changedFields.Sort(StringComparer.Ordinal);
        var auditInserted = await InsertAuditAsync(connection, transaction, FollowUpUpdatedEventType,
            null, eventKey, new
            {
                followUpId,
                experienceId = row.ExperienceId,
                scopeId,
                operationId,
                reasonCode,
                oldState = ExperiencePolicy.ToWire(row.State),
                newState = ExperiencePolicy.ToWire(state),
                oldVersion = currentVersion,
                newVersion,
                changedFields,
                requestFingerprint,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
        if (auditInserted != 1)
        {
            throw new InvalidOperationException("The follow-up update audit event could not be recorded.");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<ExperienceDeletionResult> DeleteAsync(
        string experienceId,
        string scopeId,
        string operationId,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateExperienceId(experienceId);
        ExperiencePolicy.ValidateScopeId(scopeId);
        ExperiencePolicy.ValidateOperationId(operationId);
        ExperiencePolicy.ValidateReasonCode(reasonCode);
        var tombstoneId = $"experience.delete:{operationId}";

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);

        var priorDetails = await ScalarAsync(connection, transaction, """
            SELECT details_json FROM AuditEvents
            WHERE event_key=$key AND event_type='experience.deleted'
            LIMIT 1;
            """, cancellationToken, ("$key", tombstoneId)).ConfigureAwait(false);
        if (priorDetails is not null)
        {
            var prior = TryParseMatchingPriorDeletion(priorDetails, experienceId, scopeId,
                reasonCode, tombstoneId);
            if (prior is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return prior;
            }

            await AuditDeletionConflictAsync(connection, transaction, operationId, experienceId,
                scopeId, reasonCode, tombstoneId, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            throw new ExperienceOperationIdConflictException(
                "operationId was already used for a different deletion.");
        }

        await RequireScopeAsync(connection, transaction, scopeId, cancellationToken)
            .ConfigureAwait(false);
        var baseRecord = await LoadBaseExperienceAsync(connection, transaction, experienceId,
            scopeId, cancellationToken).ConfigureAwait(false)
            ?? throw new ExperienceNotFoundException("Experience was not found.");
        var now = clock.UtcNow;
        var decisionCount = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM ExperienceDecisions WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        var followUpCount = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        var entityLinkCount = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM ExperienceEntities WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        var artifactLinkCount = await ScalarLongAsync(connection, transaction,
            "SELECT COUNT(*) FROM ExperienceArtifacts WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction,
            "DELETE FROM ExperienceDecisions WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            "DELETE FROM FollowUps WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            "DELETE FROM ExperienceEntities WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction,
            "DELETE FROM ExperienceArtifacts WHERE experience_id=$id;", cancellationToken,
            ("$id", experienceId)).ConfigureAwait(false);
        var embeddingsRemoved = await DeleteExperienceDerivedRowsAsync(connection, transaction,
            experienceId, cancellationToken).ConfigureAwait(false);

        // Keep the unique task_id identity as a content-scrubbed deleted row so RecordAsync cannot
        // silently recreate the task experience after deletion. Owned child rows are removed above.
        var scrubbed = await ExecuteAsync(connection, transaction, """
            UPDATE TaskExperiences
            SET status='deleted',
                session_id=NULL,
                objective='',
                objective_hash='',
                content_hash='',
                started_utc=NULL,
                completed_utc=NULL,
                execution_summary=NULL,
                outcome_summary=NULL,
                decision_summary=NULL,
                importance=0,
                sensitivity='normal',
                source_trust='system',
                last_verified_utc=NULL,
                derived_stale=0
            WHERE experience_id=$id AND scope_id=$scope AND status<>'deleted';
            """, cancellationToken, ("$id", experienceId), ("$scope", scopeId))
            .ConfigureAwait(false);
        if (scrubbed != 1)
        {
            throw new InvalidOperationException(
                "Experience deletion did not scrub exactly one in-scope record.");
        }

        // Experience-derived task-outcome memory is retained for review but can no longer be
        // asserted as sourced from a live experience. Only same-scope memory referencing this
        // experience or its logical task identity is affected.
        var memoryMarked = await ExecuteAsync(connection, transaction, """
            UPDATE MemoryItems SET source_state='source_deleted', updated_utc=$now
            WHERE scope_id=$scope AND source_kind='task_outcome'
              AND source_ref IN ($task, $experience);
            """, cancellationToken, ("$now", ExperiencePolicy.Format(now)),
            ("$scope", scopeId), ("$task", baseRecord.TaskId), ("$experience", experienceId))
            .ConfigureAwait(false);

        await EnsureForeignKeyIntegrityAsync(connection, transaction, cancellationToken)
            .ConfigureAwait(false);
        var auditInserted = await InsertAuditAsync(connection, transaction, "experience.deleted",
            baseRecord.TaskId, tombstoneId, new
            {
                experienceId,
                scopeId,
                taskId = baseRecord.TaskId,
                outcome = ExperiencePolicy.ToWire(baseRecord.Outcome),
                contentHash = baseRecord.ContentHash,
                reasonCode,
                operationId,
                tombstoneId,
                actor = "owner",
                deletedUtc = ExperiencePolicy.Format(now),
                decisionsDeleted = decisionCount,
                followUpsDeleted = followUpCount,
                entityLinksDeleted = entityLinkCount,
                artifactLinksDeleted = artifactLinkCount,
                embeddingsDeleted = embeddingsRemoved,
                memoryMarkedSourceDeleted = memoryMarked
            }, now, cancellationToken).ConfigureAwait(false);
        if (auditInserted != 1)
        {
            throw new ExperienceOperationIdConflictException(
                "The deletion operation ID was already recorded.");
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new ExperienceDeletionResult(
            baseRecord.ExperienceId,
            baseRecord.ScopeId,
            baseRecord.TaskId,
            baseRecord.Outcome,
            tombstoneId,
            AlreadyDeleted: false);
    }

    private static async Task InsertDecisionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string decisionId,
        string experienceId,
        DecisionDraft draft,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, """
            INSERT INTO ExperienceDecisions(decision_id, experience_id, summary, rationale, decided_utc)
            VALUES ($id, $experience, $summary, $rationale, $decided);
            """, cancellationToken, ("$id", decisionId), ("$experience", experienceId),
            ("$summary", draft.Summary), ("$rationale", draft.Rationale),
            ("$decided", ExperiencePolicy.Format(now))).ConfigureAwait(false);
    }

    private static async Task InsertFollowUpAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string followUpId,
        string experienceId,
        FollowUpDraft draft,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, """
            INSERT INTO FollowUps(
                follow_up_id, experience_id, source_kind, source_ref, scope_id, text, due_utc,
                priority, state, created_utc, updated_utc, decided_by)
            VALUES (
                $id, $experience, $sourceKind, $sourceRef, $scope, $text, $due,
                $priority, $state, $created, $updated, $decidedBy);
            """, cancellationToken, ("$id", followUpId), ("$experience", experienceId),
            ("$sourceKind", ExperiencePolicy.ToWire(draft.SourceKind)),
            ("$sourceRef", draft.SourceRef), ("$scope", draft.ScopeId), ("$text", draft.Text),
            ("$due", NullableDate(draft.DueUtc)), ("$priority", draft.Priority),
            ("$state", ExperiencePolicy.ToWire(draft.State)),
            ("$created", ExperiencePolicy.Format(now)),
            ("$updated", ExperiencePolicy.Format(now)), ("$decidedBy", draft.DecidedBy))
            .ConfigureAwait(false);
    }

    private static async Task<TaskExperience?> LoadExperienceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        var baseRecord = await LoadBaseExperienceAsync(connection, transaction, experienceId,
            scopeId, cancellationToken).ConfigureAwait(false);
        return baseRecord is null
            ? null
            : await PopulateRelatedAsync(connection, transaction, baseRecord, cancellationToken)
                .ConfigureAwait(false);
    }

    private static async Task<TaskExperience?> LoadBaseExperienceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ExperienceColumns} FROM TaskExperiences
            WHERE experience_id=$id AND scope_id=$scope AND status<>'deleted'
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", experienceId);
        command.Parameters.AddWithValue("$scope", scopeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadExperience(reader)
            : null;
    }

    private static async Task<TaskExperience> PopulateRelatedAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        TaskExperience experience,
        CancellationToken cancellationToken)
    {
        var decisions = new List<ExperienceDecision>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT d.decision_id, d.experience_id, d.summary, d.rationale, d.decided_utc
                FROM ExperienceDecisions d
                JOIN TaskExperiences e ON e.experience_id=d.experience_id
                WHERE d.experience_id=$id AND e.scope_id=$scope
                ORDER BY d.decided_utc, d.decision_id;
                """;
            command.Parameters.AddWithValue("$id", experience.ExperienceId);
            command.Parameters.AddWithValue("$scope", experience.ScopeId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                decisions.Add(new ExperienceDecision
                {
                    DecisionId = reader.GetString(0),
                    ExperienceId = reader.GetString(1),
                    Summary = reader.GetString(2),
                    Rationale = reader.IsDBNull(3) ? null : reader.GetString(3),
                    DecidedUtc = ExperiencePolicy.Parse(reader.GetString(4))
                });
            }
        }

        var followUps = new List<FollowUp>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT f.follow_up_id, f.experience_id, f.source_kind, f.source_ref, f.scope_id,
                       f.text, f.due_utc, f.priority, f.state, f.created_utc, f.updated_utc,
                       f.decided_by
                FROM FollowUps f
                JOIN TaskExperiences e ON e.experience_id=f.experience_id
                WHERE f.experience_id=$id AND f.scope_id=$scope AND e.scope_id=$scope
                ORDER BY f.created_utc, f.follow_up_id;
                """;
            command.Parameters.AddWithValue("$id", experience.ExperienceId);
            command.Parameters.AddWithValue("$scope", experience.ScopeId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                followUps.Add(new FollowUp
                {
                    FollowUpId = reader.GetString(0),
                    ExperienceId = reader.IsDBNull(1) ? null : reader.GetString(1),
                    SourceKind = ParseEnum<FollowUpSourceKind>(reader.GetString(2)),
                    SourceRef = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ScopeId = reader.GetString(4),
                    Text = reader.GetString(5),
                    DueUtc = reader.IsDBNull(6) ? null : ExperiencePolicy.Parse(reader.GetString(6)),
                    Priority = reader.GetString(7),
                    State = ParseEnum<FollowUpState>(reader.GetString(8)),
                    CreatedUtc = ExperiencePolicy.Parse(reader.GetString(9)),
                    UpdatedUtc = ExperiencePolicy.Parse(reader.GetString(10)),
                    DecidedBy = reader.IsDBNull(11) ? null : reader.GetString(11)
                });
            }
        }

        var entities = new List<ExperienceEntityLink>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ee.experience_id, ee.entity_id
                FROM ExperienceEntities ee
                JOIN TaskExperiences e ON e.experience_id=ee.experience_id
                JOIN MemoryEntities me ON me.entity_id=ee.entity_id
                WHERE ee.experience_id=$id AND e.scope_id=$scope AND me.scope_id=$scope
                ORDER BY ee.entity_id;
                """;
            command.Parameters.AddWithValue("$id", experience.ExperienceId);
            command.Parameters.AddWithValue("$scope", experience.ScopeId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                entities.Add(new ExperienceEntityLink
                {
                    ExperienceId = reader.GetString(0),
                    EntityId = reader.GetString(1)
                });
            }
        }

        var artifacts = new List<ExperienceArtifactLink>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT ea.experience_id, ea.artifact_id, ea.role
                FROM ExperienceArtifacts ea
                JOIN TaskExperiences e ON e.experience_id=ea.experience_id
                JOIN Artifacts a ON a.artifact_id=ea.artifact_id
                WHERE ea.experience_id=$id AND e.scope_id=$scope AND a.scope_id=$scope
                ORDER BY ea.artifact_id, ea.role;
                """;
            command.Parameters.AddWithValue("$id", experience.ExperienceId);
            command.Parameters.AddWithValue("$scope", experience.ScopeId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                artifacts.Add(new ExperienceArtifactLink
                {
                    ExperienceId = reader.GetString(0),
                    ArtifactId = reader.GetString(1),
                    Role = ParseEnum<ExperienceArtifactRole>(reader.GetString(2))
                });
            }
        }

        return experience with
        {
            Decisions = decisions,
            FollowUps = followUps,
            Entities = entities,
            Artifacts = artifacts
        };
    }

    private static TaskExperience ReadExperience(SqliteDataReader reader) => new()
    {
        ExperienceId = reader.GetString(0),
        TaskId = reader.GetString(1),
        SessionId = reader.IsDBNull(2) ? null : reader.GetString(2),
        ScopeId = reader.GetString(3),
        Objective = reader.GetString(4),
        ObjectiveHash = reader.GetString(5),
        CreatedUtc = ExperiencePolicy.Parse(reader.GetString(6)),
        StartedUtc = reader.IsDBNull(7) ? null : ExperiencePolicy.Parse(reader.GetString(7)),
        CompletedUtc = reader.IsDBNull(8) ? null : ExperiencePolicy.Parse(reader.GetString(8)),
        Outcome = ParseEnum<ExperienceOutcome>(reader.GetString(9)),
        ExecutionSummary = reader.IsDBNull(10) ? null : reader.GetString(10),
        OutcomeSummary = reader.IsDBNull(11) ? null : reader.GetString(11),
        DecisionSummary = reader.IsDBNull(12) ? null : reader.GetString(12),
        Importance = reader.GetInt32(13),
        Sensitivity = ParseEnum<ExperienceSensitivity>(reader.GetString(14)),
        RetentionClass = ParseEnum<ExperienceRetentionClass>(reader.GetString(15)),
        Status = ParseEnum<ExperienceStatus>(reader.GetString(16)),
        SourceTrust = ParseEnum<ExperienceSourceTrust>(reader.GetString(17)),
        PolicyVersion = reader.GetString(18),
        LastVerifiedUtc = reader.IsDBNull(19) ? null : ExperiencePolicy.Parse(reader.GetString(19)),
        ContentHash = reader.GetString(20),
        DerivedStale = reader.GetInt32(21) != 0
    };

    private static ExperienceHit ReadHit(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.GetString(5),
        ParseEnum<ExperienceOutcome>(reader.GetString(6)),
        ParseEnum<ExperienceStatus>(reader.GetString(7)),
        ExperiencePolicy.Parse(reader.GetString(8)),
        reader.IsDBNull(9) ? null : ExperiencePolicy.Parse(reader.GetString(9)),
        reader.GetInt32(10),
        ParseEnum<ExperienceSensitivity>(reader.GetString(11)),
        reader.GetString(12));

    private static async Task<TaskIdentity?> FindTaskIdentityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT experience_id, scope_id, objective_hash, status FROM TaskExperiences
            WHERE task_id=$task LIMIT 1;
            """;
        command.Parameters.AddWithValue("$task", taskId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new TaskIdentity(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3))
            : null;
    }

    private static async Task RequireScopeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string scopeId,
        CancellationToken cancellationToken)
    {
        var found = await ScalarAsync(connection, transaction,
            "SELECT scope_id FROM MemoryScopes WHERE scope_id=$id LIMIT 1;", cancellationToken,
            ("$id", scopeId)).ConfigureAwait(false);
        if (found is null)
        {
            throw new ExperienceNotFoundException("Scope was not found.");
        }
    }

    private static async Task RequireExperienceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        var found = await ScalarAsync(connection, transaction, """
            SELECT experience_id FROM TaskExperiences
            WHERE experience_id=$id AND scope_id=$scope AND status<>'deleted'
            LIMIT 1;
            """, cancellationToken, ("$id", experienceId), ("$scope", scopeId))
            .ConfigureAwait(false);
        if (found is null)
        {
            throw new ExperienceNotFoundException("Experience was not found.");
        }
    }

    private static async Task RequireEntityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string entityId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        var found = await ScalarAsync(connection, transaction, """
            SELECT entity_id FROM MemoryEntities
            WHERE entity_id=$id AND scope_id=$scope LIMIT 1;
            """, cancellationToken, ("$id", entityId), ("$scope", scopeId)).ConfigureAwait(false);
        if (found is null)
        {
            throw new ExperienceValidationException(
                "An associated entity was not found in the experience scope.");
        }
    }

    private static async Task RequireArtifactAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string artifactId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        var found = await ScalarAsync(connection, transaction, """
            SELECT artifact_id FROM Artifacts
            WHERE artifact_id=$id AND scope_id=$scope LIMIT 1;
            """, cancellationToken, ("$id", artifactId), ("$scope", scopeId))
            .ConfigureAwait(false);
        if (found is null)
        {
            throw new ExperienceValidationException(
                "An associated artifact was not found in the experience scope.");
        }
    }

    private static async Task<int> DeleteExperienceDerivedRowsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string experienceId,
        CancellationToken cancellationToken)
    {
        var removed = await ExecuteAsync(connection, transaction, """
            DELETE FROM Embeddings WHERE owner_kind='experience' AND owner_id=$id;
            """, cancellationToken, ("$id", experienceId)).ConfigureAwait(false);
        if (await TableExistsAsync(connection, transaction, "SearchIndex", cancellationToken)
                .ConfigureAwait(false))
        {
            await ExecuteAsync(connection, transaction, """
                DELETE FROM SearchIndex WHERE owner_kind='experience' AND owner_id=$id;
                """, cancellationToken, ("$id", experienceId)).ConfigureAwait(false);
        }

        if (await TableExistsAsync(connection, transaction, "SearchTerms", cancellationToken)
                .ConfigureAwait(false))
        {
            await ExecuteAsync(connection, transaction, """
                DELETE FROM SearchTerms WHERE owner_kind='experience' AND owner_id=$id;
                """, cancellationToken, ("$id", experienceId)).ConfigureAwait(false);
        }

        return removed;
    }

    private static async Task EnsureForeignKeyIntegrityAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException(
                "Foreign key integrity check failed after experience deletion.");
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(connection, transaction, """
            SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name=$name LIMIT 1;
            """, cancellationToken, ("$name", table)).ConfigureAwait(false);
        return value is not null;
    }

    private static async Task<int> InsertAuditAsync(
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
        return await ExecuteAsync(connection, transaction, """
            INSERT OR IGNORE INTO AuditEvents(
                task_id, event_type, correlation_id, details_json, created_utc, event_key)
            VALUES (
                (SELECT task_id FROM Tasks WHERE task_id=$task),
                $type, NULL, $details, $now, $key);
            """, cancellationToken, ("$task", taskId), ("$type", eventType),
            ("$details", json), ("$now", ExperiencePolicy.Format(now)), ("$key", eventKey))
            .ConfigureAwait(false);
    }

    private async Task AuditDeletionConflictAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string operationId,
        string experienceId,
        string scopeId,
        string reasonCode,
        string tombstoneId,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var fingerprint = ComputeDeletionRequestFingerprint(operationId, experienceId, scopeId,
            reasonCode);
        var eventKey = $"experience.delete_conflict:{operationId}:{fingerprint}";
        var inserted = await InsertAuditAsync(connection, transaction,
            "experience.delete_conflict", null, eventKey, new
            {
                classification = "operation_id_conflict",
                operationId,
                experienceId,
                scopeId,
                tombstoneId,
                requestFingerprint = fingerprint,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
        if (inserted != 1)
        {
            // A duplicate identical conflict is idempotent; any other ignored insert means the
            // audit could not be recorded and must fail rather than silently pass.
            var existingType = await ScalarAsync(connection, transaction,
                "SELECT event_type FROM AuditEvents WHERE event_key=$key LIMIT 1;", cancellationToken,
                ("$key", eventKey)).ConfigureAwait(false);
            if (!string.Equals(existingType, "experience.delete_conflict", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The deletion conflict audit event could not be recorded.");
            }
        }
    }

    private static string ComputeDeletionRequestFingerprint(
        string operationId,
        string experienceId,
        string scopeId,
        string reasonCode)
    {
        var builder = new StringBuilder("experience-delete-request-v1;");
        AppendHashPart(builder, operationId);
        AppendHashPart(builder, experienceId);
        AppendHashPart(builder, scopeId);
        AppendHashPart(builder, reasonCode);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static ExperienceDeletionResult? TryParseMatchingPriorDeletion(
        string detailsJson,
        string experienceId,
        string scopeId,
        string reasonCode,
        string tombstoneId)
    {
        try
        {
            using var document = JsonDocument.Parse(detailsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                    "The stored experience deletion audit is invalid.");
            }

            var storedExperience = RequireAuditString(root, "experienceId");
            var storedScope = RequireAuditString(root, "scopeId");
            var storedReason = RequireAuditString(root, "reasonCode");
            var taskId = RequireAuditString(root, "taskId");
            var storedOutcome = RequireAuditString(root, "outcome");
            if (!ExperiencePolicy.TryParseWire<ExperienceOutcome>(storedOutcome, out var outcome))
            {
                throw new InvalidOperationException(
                    "The stored experience deletion audit is invalid.");
            }

            if (!string.Equals(storedExperience, experienceId, StringComparison.Ordinal) ||
                !string.Equals(storedScope, scopeId, StringComparison.Ordinal) ||
                !string.Equals(storedReason, reasonCode, StringComparison.Ordinal))
            {
                return null;
            }

            return new ExperienceDeletionResult(
                experienceId,
                scopeId,
                taskId,
                outcome,
                tombstoneId,
                AlreadyDeleted: true);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The stored experience deletion audit is invalid.");
        }
    }

    private static string RequireAuditString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
        {
            throw new InvalidOperationException("The stored experience deletion audit is invalid.");
        }

        return element.GetString()!;
    }

    private static string ComputeContentHash(ExperienceDraft draft) =>
        ComputeContentHash(draft.Objective, draft.Outcome, draft.ExecutionSummary,
            draft.OutcomeSummary, draft.DecisionSummary);

    private static string ComputeContentHash(
        string objective,
        ExperienceOutcome outcome,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary)
    {
        var builder = new StringBuilder("experience-content-v1;");
        AppendHashPart(builder, objective);
        AppendHashPart(builder, ExperiencePolicy.ToWire(outcome));
        AppendHashPart(builder, executionSummary);
        AppendHashPart(builder, outcomeSummary);
        AppendHashPart(builder, decisionSummary);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static void AppendHashPart(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-:");
            return;
        }

        builder.Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value);
    }

    private static string ComputeFilterFingerprint(ExperienceQuery query)
    {
        var builder = new StringBuilder("experience-search-v1;");
        AppendHashPart(builder, query.Outcome is { } outcome
            ? ExperiencePolicy.ToWire(outcome)
            : null);
        AppendHashPart(builder, query.EntityId);
        AppendHashPart(builder, query.CreatedFromUtc is { } from
            ? ExperiencePolicy.Format(from)
            : null);
        AppendHashPart(builder, query.CreatedToUtc is { } to
            ? ExperiencePolicy.Format(to)
            : null);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static FollowUp ReadFollowUp(SqliteDataReader reader) => new()
    {
        FollowUpId = reader.GetString(0),
        ExperienceId = reader.IsDBNull(1) ? null : reader.GetString(1),
        SourceKind = ParseEnum<FollowUpSourceKind>(reader.GetString(2)),
        SourceRef = reader.IsDBNull(3) ? null : reader.GetString(3),
        ScopeId = reader.GetString(4),
        Text = reader.GetString(5),
        DueUtc = reader.IsDBNull(6) ? null : ExperiencePolicy.Parse(reader.GetString(6)),
        Priority = reader.GetString(7),
        State = ParseEnum<FollowUpState>(reader.GetString(8)),
        CreatedUtc = ExperiencePolicy.Parse(reader.GetString(9)),
        UpdatedUtc = ExperiencePolicy.Parse(reader.GetString(10)),
        DecidedBy = reader.IsDBNull(11) ? null : reader.GetString(11)
    };

    private static async Task<FollowUp?> LoadFollowUpForUpdateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string followUpId,
        string scopeId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT f.follow_up_id, f.experience_id, f.source_kind, f.source_ref, f.scope_id,
                   f.text, f.due_utc, f.priority, f.state, f.created_utc, f.updated_utc,
                   f.decided_by
            FROM FollowUps f
            WHERE f.follow_up_id=$id AND f.scope_id=$scope
              AND (f.experience_id IS NULL OR EXISTS (
                    SELECT 1 FROM TaskExperiences e
                    WHERE e.experience_id=f.experience_id AND e.scope_id=$scope
                      AND e.status<>'deleted'))
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", followUpId);
        command.Parameters.AddWithValue("$scope", scopeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadFollowUp(reader)
            : null;
    }

    private (IReadOnlyList<T> Items, string? ContinuationToken) ApplyPageSelection<T>(
        T[] candidates,
        int fetchedCount,
        int offset,
        string tag,
        string binding,
        PageItemSelector<T> selectCount)
    {
        string? TokenFor(int count) => fetchedCount > count
            ? EncodeCompactToken(tag, binding, checked(offset + count))
            : null;
        var selected = selectCount(candidates, TokenFor);
        if (selected < 0 || selected > candidates.Length)
        {
            throw new InvalidOperationException("Page selection returned an invalid item count.");
        }

        IReadOnlyList<T> items = selected == candidates.Length
            ? candidates
            : candidates.Take(selected).ToArray();
        return (items, TokenFor(selected));
    }

    private static string ComputeBindingFingerprint(string tag, string scopeId, string target)
    {
        var builder = new StringBuilder(tag).Append(';');
        AppendHashPart(builder, scopeId);
        AppendHashPart(builder, target);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static string ComputeFollowUpFilterFingerprint(FollowUpQuery query)
    {
        var builder = new StringBuilder("followup-list-filter-v1;");
        AppendHashPart(builder, query.ExperienceId);
        AppendHashPart(builder, query.State is { } state ? ExperiencePolicy.ToWire(state) : null);
        AppendHashPart(builder, query.SourceKind is { } sourceKind
            ? ExperiencePolicy.ToWire(sourceKind)
            : null);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static string ComputeCorrectionFingerprint(
        string operationId,
        string experienceId,
        string scopeId,
        string expectedContentHash,
        string reasonCode,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary)
    {
        var builder = new StringBuilder("experience-correct-request-v1;");
        AppendHashPart(builder, operationId);
        AppendHashPart(builder, experienceId);
        AppendHashPart(builder, scopeId);
        AppendHashPart(builder, expectedContentHash);
        AppendHashPart(builder, reasonCode);
        AppendHashPart(builder, executionSummary);
        AppendHashPart(builder, outcomeSummary);
        AppendHashPart(builder, decisionSummary);
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private static string ComputeFollowUpUpdateFingerprint(
        string operationId,
        string scopeId,
        string followUpId,
        string expectedVersion,
        string reasonCode,
        string text,
        DateTimeOffset? dueUtc,
        string priority,
        FollowUpState state)
    {
        var builder = new StringBuilder("followup-update-request-v1;");
        AppendHashPart(builder, operationId);
        AppendHashPart(builder, scopeId);
        AppendHashPart(builder, followUpId);
        AppendHashPart(builder, expectedVersion);
        AppendHashPart(builder, reasonCode);
        AppendHashPart(builder, text);
        AppendHashPart(builder, dueUtc is { } due ? ExperiencePolicy.Format(due.ToUniversalTime()) : null);
        AppendHashPart(builder, priority);
        AppendHashPart(builder, ExperiencePolicy.ToWire(state));
        return ExperiencePolicy.Hash(builder.ToString());
    }

    private string EncodeCompactToken(string tag, string binding, int offset) =>
        continuationTokens.Issue(tag, binding, offset);

    private int DecodeCompactToken(string? token, string tag, string binding) =>
        continuationTokens.Read(token, tag, binding);

    private async Task AuditCorrectionConflictAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string operationId,
        string experienceId,
        string scopeId,
        string requestFingerprint,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await InsertConflictAuditAsync(connection, transaction, CorrectionConflictEventType,
            $"experience.correct_conflict:{operationId}:{requestFingerprint}", new
            {
                classification = "operation_id_conflict",
                operationId,
                experienceId,
                scopeId,
                requestFingerprint,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
    }

    private async Task AuditFollowUpConflictAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string operationId,
        string followUpId,
        string scopeId,
        string requestFingerprint,
        CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        await InsertConflictAuditAsync(connection, transaction,
            FollowUpUpdateConflictEventType,
            $"followup.update_conflict:{operationId}:{requestFingerprint}", new
            {
                classification = "operation_id_conflict",
                operationId,
                followUpId,
                scopeId,
                requestFingerprint,
                timestamp = ExperiencePolicy.Format(now)
            }, now, cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertConflictAuditAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string eventType,
        string eventKey,
        object details,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var inserted = await InsertAuditAsync(connection, transaction, eventType, null, eventKey,
            details, now, cancellationToken).ConfigureAwait(false);
        if (inserted != 1)
        {
            // A duplicate identical conflict is idempotent; any other ignored insert means the
            // audit could not be recorded and must fail rather than silently pass.
            var existingType = await ScalarAsync(connection, transaction,
                "SELECT event_type FROM AuditEvents WHERE event_key=$key LIMIT 1;",
                cancellationToken, ("$key", eventKey)).ConfigureAwait(false);
            if (!string.Equals(existingType, eventType, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The conflict audit event could not be recorded.");
            }
        }
    }

    private static CorrectionAudit ParseCorrectionAudit(string detailsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(detailsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("The stored experience correction audit is invalid.");
            }

            return new CorrectionAudit(
                RequireStoredString(root, "experienceId"),
                RequireStoredString(root, "taskId"),
                RequireStoredString(root, "scopeId"),
                RequireStoredString(root, "requestFingerprint"),
                RequireStoredString(root, "newContentHash"),
                RequireStoredStringArray(root, "changedFields", 3));
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The stored experience correction audit is invalid.");
        }
    }

    private static FollowUpUpdateAudit ParseFollowUpUpdateAudit(string detailsJson)
    {
        try
        {
            using var document = JsonDocument.Parse(detailsJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException("The stored follow-up update audit is invalid.");
            }

            return new FollowUpUpdateAudit(
                RequireStoredString(root, "followUpId"),
                RequireStoredString(root, "scopeId"),
                RequireStoredString(root, "requestFingerprint"),
                RequireStoredString(root, "newVersion"));
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("The stored follow-up update audit is invalid.");
        }
    }

    private static string RequireStoredString(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(element.GetString()))
        {
            throw new InvalidOperationException("The stored mutation audit is invalid.");
        }

        return element.GetString()!;
    }

    private static string[] RequireStoredStringArray(
        JsonElement root,
        string propertyName,
        int maximumLength)
    {
        if (!root.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("The stored mutation audit is invalid.");
        }

        var values = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.GetString()))
            {
                throw new InvalidOperationException("The stored mutation audit is invalid.");
            }

            values.Add(item.GetString()!);
            if (values.Count > maximumLength)
            {
                throw new InvalidOperationException("The stored mutation audit is invalid.");
            }
        }

        if (values.Count == 0)
        {
            throw new InvalidOperationException("The stored mutation audit is invalid.");
        }

        return values.ToArray();
    }

    private static bool SameInstant(DateTimeOffset? first, DateTimeOffset? second) =>
        (first is null && second is null) ||
        (first is { } left && second is { } right && left.ToUniversalTime() == right.ToUniversalTime());

    private static T ParseEnum<T>(string text) where T : struct, Enum =>
        ExperiencePolicy.TryParseWire<T>(text, out var value)
            ? value
            : throw new InvalidOperationException("Stored experience data is invalid.");

    private static string? NullableDate(DateTimeOffset? value) =>
        value is { } date ? ExperiencePolicy.Format(date) : null;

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

    private sealed record TaskIdentity(
        string ExperienceId,
        string ScopeId,
        string ObjectiveHash,
        string Status);

    private sealed record CorrectionAudit(
        string ExperienceId,
        string TaskId,
        string ScopeId,
        string RequestFingerprint,
        string NewContentHash,
        string[] ChangedFields);

    private sealed record FollowUpUpdateAudit(
        string FollowUpId,
        string ScopeId,
        string RequestFingerprint,
        string NewVersion);
}
