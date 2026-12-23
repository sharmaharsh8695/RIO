using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Rio.Persistence;

/// <summary>
/// Content-free inventory of the durable Phase 1 tables. It is captured before a migration (or a
/// backup) and compared afterwards. Hashes are computed in memory and only the hashes are retained;
/// task text, checkpoint bodies and audit details are never logged or included in reports.
/// </summary>
public sealed record DatabaseBaseline(
    int UserVersion,
    IReadOnlyDictionary<string, long> TableCounts,
    IReadOnlyDictionary<string, int> TaskStates,
    IReadOnlyDictionary<string, string> KeyHashes);

public static class DatabaseInventory
{
    public static readonly IReadOnlyList<string> Phase1Tables =
    [
        "Sessions",
        "Tasks",
        "Messages",
        "TaskSteps",
        "Checkpoints",
        "StateTransitions",
        "AuditEvents"
    ];

    private static readonly IReadOnlyList<KeyValuePair<string, string>> KeyQueries =
    [
        new("Sessions", "SELECT session_id FROM Sessions ORDER BY session_id;"),
        new("Tasks",
            "SELECT task_id, session_id, client_submission_id, payload_hash, state, created_utc, updated_utc, " +
            "result_json, error_code, error_message, cancellation_requested FROM Tasks ORDER BY task_id;"),
        new("Messages", "SELECT message_id, task_id, session_id, role, created_utc FROM Messages ORDER BY message_id;"),
        new("TaskSteps",
            "SELECT task_id, step_id, description, dependencies_json, expected_outcome, status " +
            "FROM TaskSteps ORDER BY task_id, step_id;"),
        new("Checkpoints", "SELECT task_id, checkpoint_json, updated_utc FROM Checkpoints ORDER BY task_id;"),
        new("StateTransitions",
            "SELECT transition_id, task_id, from_state, to_state, reason, created_utc " +
            "FROM StateTransitions ORDER BY transition_id;"),
        new("AuditEvents",
            "SELECT event_id, task_id, event_type, correlation_id, created_utc FROM AuditEvents ORDER BY event_id;")
    ];

    public static async Task<DatabaseBaseline> CaptureAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        int userVersion,
        CancellationToken cancellationToken)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in Phase1Tables)
        {
            counts[table] = await ScalarLongAsync(
                connection, transaction, $"SELECT COUNT(*) FROM {table};", cancellationToken).ConfigureAwait(false);
        }

        var states = new Dictionary<string, int>(StringComparer.Ordinal);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT state, COUNT(*) FROM Tasks GROUP BY state ORDER BY state;";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                states[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, sql) in KeyQueries)
        {
            hashes[name] = await HashRowsAsync(connection, transaction, sql, cancellationToken).ConfigureAwait(false);
        }

        return new DatabaseBaseline(userVersion, counts, states, hashes);
    }

    private static async Task<long> ScalarLongAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
    }

    private static async Task<string> HashRowsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            for (var index = 0; index < reader.FieldCount; index++)
            {
                var value = reader.GetValue(index);
                var text = value is DBNull
                    ? "\u0000"
                    : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
                hash.AppendData(Encoding.UTF8.GetBytes(text));
                hash.AppendData([0x1F]);
            }

            hash.AppendData([0x1E]);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}

/// <summary>
/// Reopens a database (a migrated result or a backup) and verifies it against a content-free
/// baseline. Failure identifiers contain table/check names only.
/// </summary>
public static class DatabaseVerifier
{
    public static async Task<IReadOnlyList<string>> VerifyAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        DatabaseBaseline baseline,
        int expectedVersion,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        try
        {
            var version = await ScalarLongAsync(connection, transaction, "PRAGMA user_version;", cancellationToken)
                .ConfigureAwait(false);
            if (version != expectedVersion)
            {
                failures.Add("user_version");
            }

            var integrity = Convert.ToString(
                await ScalarAsync(connection, transaction, "PRAGMA integrity_check;", cancellationToken)
                    .ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (!string.Equals(integrity, "ok", StringComparison.Ordinal))
            {
                failures.Add("integrity");
            }

            foreach (var table in DatabaseInventory.Phase1Tables)
            {
                var count = await ScalarLongAsync(
                    connection, transaction, $"SELECT COUNT(*) FROM {table};", cancellationToken).ConfigureAwait(false);
                if (!baseline.TableCounts.TryGetValue(table, out var expected) || count != expected)
                {
                    failures.Add($"count:{table}");
                }
            }

            var states = new Dictionary<string, int>(StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT state, COUNT(*) FROM Tasks GROUP BY state ORDER BY state;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    states[reader.GetString(0)] = reader.GetInt32(1);
                }
            }

            if (!StatesEqual(states, baseline.TaskStates))
            {
                failures.Add("task_states");
            }

            var currentHashes = await DatabaseInventory.CaptureAsync(
                connection, transaction, baseline.UserVersion, cancellationToken).ConfigureAwait(false);
            foreach (var (name, expectedHash) in baseline.KeyHashes)
            {
                if (!currentHashes.KeyHashes.TryGetValue(name, out var actual) ||
                    !string.Equals(actual, expectedHash, StringComparison.Ordinal))
                {
                    failures.Add($"keyhash:{name}");
                }
            }

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "SELECT checkpoint_json FROM Checkpoints ORDER BY task_id;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        using var _ = JsonDocument.Parse(reader.GetString(0));
                    }
                    catch (JsonException)
                    {
                        failures.Add("checkpoint_json");
                        break;
                    }
                }
            }

            await using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    failures.Add("foreign_keys");
                }
            }
        }
        catch (SqliteException)
        {
            failures.Add("database");
        }

        return failures;
    }

    private static bool StatesEqual(
        IReadOnlyDictionary<string, int> actual,
        IReadOnlyDictionary<string, int> expected)
    {
        if (actual.Count != expected.Count)
        {
            return false;
        }

        foreach (var (state, count) in expected)
        {
            if (!actual.TryGetValue(state, out var actualCount) || actualCount != count)
            {
                return false;
            }
        }

        return true;
    }

    private static async Task<long> ScalarLongAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken) =>
        Convert.ToInt64(
            await ScalarAsync(connection, transaction, sql, cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

    private static async Task<object?> ScalarAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }
}
