using Microsoft.Data.Sqlite;

namespace Rio.Persistence;

/// <summary>
/// The immutable Phase 1 schema (PRAGMA user_version = 1). It is retained only so that migration
/// tests can construct realistic v1 fixtures and so a brand-new empty database can be created
/// through the same definitions before the v2 migration is applied in the same transaction.
/// Phase 4 code must not add columns or tables here.
/// </summary>
internal static class SchemaV1
{
    public const int Version = 1;

    public const string CreateSql = """
        CREATE TABLE Sessions (
            session_id TEXT PRIMARY KEY NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE TABLE Tasks (
            task_id TEXT PRIMARY KEY NOT NULL,
            session_id TEXT NOT NULL REFERENCES Sessions(session_id),
            client_submission_id TEXT NOT NULL UNIQUE,
            payload_hash TEXT NOT NULL,
            state TEXT NOT NULL CHECK (state IN ('queued','running','cancel_requested','succeeded','failed','canceled','interrupted','needs_review')),
            created_utc TEXT NOT NULL,
            updated_utc TEXT NOT NULL,
            result_json TEXT NULL,
            error_code TEXT NULL,
            error_message TEXT NULL,
            cancellation_requested INTEGER NOT NULL DEFAULT 0 CHECK (cancellation_requested IN (0,1))
        );
        CREATE INDEX IX_Tasks_State_CreatedUtc ON Tasks(state, created_utc);
        CREATE TABLE Messages (
            message_id TEXT PRIMARY KEY NOT NULL,
            task_id TEXT NOT NULL REFERENCES Tasks(task_id) ON DELETE CASCADE,
            session_id TEXT NOT NULL REFERENCES Sessions(session_id),
            role TEXT NOT NULL CHECK (role IN ('user','assistant')),
            content TEXT NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IX_Messages_Task_CreatedUtc ON Messages(task_id, created_utc);
        CREATE TABLE TaskSteps (
            task_id TEXT NOT NULL REFERENCES Tasks(task_id) ON DELETE CASCADE,
            step_id TEXT NOT NULL,
            description TEXT NOT NULL,
            dependencies_json TEXT NOT NULL,
            expected_outcome TEXT NOT NULL,
            status TEXT NOT NULL,
            PRIMARY KEY (task_id, step_id)
        );
        CREATE TABLE Checkpoints (
            task_id TEXT PRIMARY KEY NOT NULL REFERENCES Tasks(task_id) ON DELETE CASCADE,
            checkpoint_json TEXT NOT NULL,
            updated_utc TEXT NOT NULL
        );
        CREATE TABLE StateTransitions (
            transition_id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT NOT NULL REFERENCES Tasks(task_id) ON DELETE CASCADE,
            from_state TEXT NULL,
            to_state TEXT NOT NULL,
            reason TEXT NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IX_StateTransitions_Task_CreatedUtc ON StateTransitions(task_id, created_utc);
        CREATE TABLE AuditEvents (
            event_id INTEGER PRIMARY KEY AUTOINCREMENT,
            task_id TEXT NULL REFERENCES Tasks(task_id) ON DELETE SET NULL,
            event_type TEXT NOT NULL,
            correlation_id TEXT NULL,
            details_json TEXT NOT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IX_AuditEvents_Task_CreatedUtc ON AuditEvents(task_id, created_utc);
        """;

    public static async Task CreateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = CreateSql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
