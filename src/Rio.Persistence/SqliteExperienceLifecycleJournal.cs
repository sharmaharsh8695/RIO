using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Experience;

namespace Rio.Persistence;

/// <summary>
/// SQLite implementation of the content-free experience lifecycle journal. It reuses the existing
/// <c>AuditEvents</c> table and deterministic event keys; no new schema or migration is required.
/// </summary>
public sealed class SqliteExperienceLifecycleJournal(SqliteDatabase database)
    : IExperienceLifecycleJournal
{
    internal const string PendingEventType = "experience.creation_pending";

    public async Task MarkCreationPendingAsync(
        string taskId,
        string attemptId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateTaskId(taskId);
        ExperiencePolicy.ValidateAttemptId(attemptId);

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await InsertPendingAsync(connection, transaction, taskId, attemptId, now, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task MarkNonTerminalTasksPendingAsync(
        string attemptId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ExperiencePolicy.ValidateAttemptId(attemptId);

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var taskIds = new List<string>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT task_id FROM Tasks
                WHERE state IN ('queued','running','cancel_requested','awaiting_approval')
                ORDER BY created_utc, task_id;
                """;
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                taskIds.Add(reader.GetString(0));
            }
        }

        foreach (var taskId in taskIds)
        {
            await InsertPendingAsync(connection, transaction, taskId, attemptId, now, cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListUnresolvedTaskIdsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.task_id
            FROM AuditEvents a
            JOIN Tasks t ON t.task_id=a.task_id
            WHERE a.event_type=$type
              AND a.task_id IS NOT NULL
              AND t.state IN ('succeeded','failed','canceled','interrupted','needs_review')
              AND NOT EXISTS (
                  SELECT 1 FROM TaskExperiences e WHERE e.task_id=a.task_id)
            GROUP BY a.task_id
            ORDER BY MIN(a.created_utc), a.task_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$type", PendingEventType);
        command.Parameters.AddWithValue("$limit", limit);
        var taskIds = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            taskIds.Add(reader.GetString(0));
        }

        return taskIds;
    }

    private static async Task InsertPendingAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        string attemptId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var details = JsonSerializer.Serialize(new
        {
            taskId,
            attemptId,
            timestamp = ExperiencePolicy.Format(now)
        }, ContractJson.Options);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO AuditEvents(
                task_id, event_type, correlation_id, details_json, created_utc, event_key)
            SELECT task_id, $type, NULL, $details, $now, $key
            FROM Tasks WHERE task_id=$task;
            """;
        command.Parameters.AddWithValue("$task", taskId);
        command.Parameters.AddWithValue("$type", PendingEventType);
        command.Parameters.AddWithValue("$details", details);
        command.Parameters.AddWithValue("$now", ExperiencePolicy.Format(now));
        command.Parameters.AddWithValue("$key", $"experience.creation_pending:{taskId}");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
