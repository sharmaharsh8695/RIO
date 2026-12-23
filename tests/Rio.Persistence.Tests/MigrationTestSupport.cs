using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Rio.Persistence;

namespace Rio.Persistence.Tests;

internal static class MigrationTestSupport
{
    public static readonly string[] Version1States =
    [
        "queued",
        "running",
        "cancel_requested",
        "succeeded",
        "failed",
        "canceled",
        "interrupted",
        "needs_review"
    ];

    public static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"rio-migration-{Guid.NewGuid():N}", "state.db");

    public static string NewBackupDirectory() =>
        Path.Combine(Path.GetTempPath(), $"rio-migration-backup-{Guid.NewGuid():N}");

    public static SqliteConnection Open(string path, bool foreignKeys = true, SqliteOpenMode mode = SqliteOpenMode.ReadWriteCreate) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            ForeignKeys = foreignKeys,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());

    public static async Task CreateVersion1DatabaseAsync(
        string path,
        bool withRows = true,
        string journalMode = "WAL")
    {
        if (journalMode is not ("WAL" or "DELETE"))
        {
            throw new ArgumentOutOfRangeException(nameof(journalMode), journalMode, "Unsupported journal mode.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var connection = Open(path);
        await connection.OpenAsync();
        await using (var create = connection.CreateCommand())
        {
            create.CommandText =
                SchemaV1.CreateSql + $" PRAGMA user_version=1; PRAGMA journal_mode={journalMode};";
            await create.ExecuteNonQueryAsync();
        }

        if (!withRows)
        {
            return;
        }

        var created = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        for (var index = 0; index < Version1States.Length; index++)
        {
            var state = Version1States[index];
            var taskId = $"task-{index:D2}";
            var sessionId = $"session-{index:D2}";
            var now = created.AddMinutes(index).ToString("O", CultureInfo.InvariantCulture);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Sessions(session_id, created_utc) VALUES ($session, $now);
                INSERT INTO Tasks(
                    task_id, session_id, client_submission_id, payload_hash, state,
                    created_utc, updated_utc, result_json, error_code, error_message, cancellation_requested)
                VALUES (
                    $task, $session, $submission, $hash, $state,
                    $now, $now, $result, $errorCode, $errorMessage, 0);
                INSERT INTO Messages(message_id, task_id, session_id, role, content, created_utc)
                VALUES ($message, $task, $session, 'user', 'fixture text', $now);
                INSERT INTO TaskSteps(
                    task_id, step_id, description, dependencies_json, expected_outcome, status)
                VALUES ($task, 'step-1', 'fixture step', '[]', 'fixture outcome', 'pending');
                INSERT INTO Checkpoints(task_id, checkpoint_json, updated_utc)
                VALUES ($task, $checkpoint, $now);
                INSERT INTO StateTransitions(
                    transition_id, task_id, from_state, to_state, reason, created_utc)
                VALUES (NULL, $task, NULL, $state, 'fixture', $now);
                INSERT INTO AuditEvents(
                    event_id, task_id, event_type, correlation_id, details_json, created_utc)
                VALUES (NULL, $task, 'task.submitted', 'correlation-1', '{"fixture":true}', $now);
                """;
            command.Parameters.AddWithValue("$session", sessionId);
            command.Parameters.AddWithValue("$task", taskId);
            command.Parameters.AddWithValue("$submission", $"submission-{index:D2}");
            command.Parameters.AddWithValue("$hash", Convert.ToHexStringLower(
                SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"payload-{index}"))));
            command.Parameters.AddWithValue("$state", state);
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$result", state == "succeeded" ? """{"kind":"clarification"}""" : DBNull.Value);
            command.Parameters.AddWithValue("$errorCode", state == "failed" ? "provider_error" : DBNull.Value);
            command.Parameters.AddWithValue("$errorMessage", state == "failed" ? "fixture failure" : DBNull.Value);
            command.Parameters.AddWithValue("$message", $"message-{index:D2}");
            command.Parameters.AddWithValue("$checkpoint", $$"""{"schemaVersion":1,"taskId":"task-{{index:D2}}","step":1}""");
            await command.ExecuteNonQueryAsync();
        }
    }

    public static async Task<DatabaseBaseline> CaptureAsync(string path, int version)
    {
        await using var connection = Open(path);
        await connection.OpenAsync();
        return await DatabaseInventory.CaptureAsync(connection, null, version, CancellationToken.None);
    }

    public static async Task<IReadOnlyList<string>> VerifyAsync(string path, DatabaseBaseline baseline, int version)
    {
        await using var connection = Open(path);
        await connection.OpenAsync();
        return await DatabaseVerifier.VerifyAsync(connection, null, baseline, version, CancellationToken.None);
    }

    public static async Task<int> ReadUserVersionAsync(string path)
    {
        await using var connection = Open(path);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    public static async Task<string> ReadJournalModeAsync(string path)
    {
        await using var connection = Open(path);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode;";
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)
            ?.ToLowerInvariant() ?? string.Empty;
    }

    public static async Task SetJournalModeAsync(string path, string journalMode)
    {
        if (journalMode is not ("WAL" or "DELETE"))
        {
            throw new ArgumentOutOfRangeException(nameof(journalMode), journalMode, "Unsupported journal mode.");
        }

        await using var connection = Open(path);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA journal_mode={journalMode};";
        var applied = Convert.ToString(
            await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
        if (!string.Equals(applied, journalMode, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Could not set the test database journal mode to {journalMode}.");
        }
    }

    public static async Task<long> CountAsync(string path, string table)
    {
        await using var connection = Open(path);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }

    public static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    public static void DeleteDatabaseDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    public static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
