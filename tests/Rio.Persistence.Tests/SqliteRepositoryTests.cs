using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Persistence;
using System.Runtime.Versioning;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class SqliteRepositoryTests
{
    [Fact]
    public async Task SubmissionIsIdempotentAndChangedPayloadIsRejected()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var first = await repository.CreateSubmissionAsync("client-id", "same text", CancellationToken.None);
            var repeated = await repository.CreateSubmissionAsync("client-id", "same text", CancellationToken.None);
            Assert.True(first.WasCreated);
            Assert.False(repeated.WasCreated);
            Assert.Equal(first.Task.TaskId, repeated.Task.TaskId);
            await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
                repository.CreateSubmissionAsync("client-id", "different text", CancellationToken.None));
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task RunningTaskIsClassifiedInterruptedWithoutResume()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var submitted = await repository.CreateSubmissionAsync("recover-id", "recover me", CancellationToken.None);
            var claimed = await repository.TryClaimNextQueuedAsync(CancellationToken.None);
            Assert.Equal(submitted.Task.TaskId, claimed?.TaskId);
            await repository.RecoverAfterUncleanShutdownAsync(CancellationToken.None);
            var recovered = await repository.GetTaskAsync(submitted.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.Interrupted, recovered?.State);
            Assert.Null(await repository.TryClaimNextQueuedAsync(CancellationToken.None));
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task MigrationCreatesVersionedSchemaAndResultIsDurable()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var accepted = await repository.CreateSubmissionAsync("durable-id", "durable task", CancellationToken.None);
            await repository.TryClaimNextQueuedAsync(CancellationToken.None);
            using var document = JsonDocument.Parse(
                """{"schemaVersion":1,"kind":"clarification","summary":"Need detail","questions":["Which?"]}""");
            await repository.CompleteAsync(accepted.Task.TaskId, TaskState.Succeeded,
                document.RootElement.Clone(), null, CancellationToken.None);
            var reopened = await repository.GetTaskAsync(accepted.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.Succeeded, reopened?.State);
            Assert.Equal("clarification", reopened?.Result?.GetProperty("kind").GetString());

            await using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version;";
                Assert.Equal(2L, Convert.ToInt64(await command.ExecuteScalarAsync()));
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task ExistingUnversionedDatabaseIsPreservedAndRejected()
    {
        var path = NewDatabasePath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE user_data(value TEXT); INSERT INTO user_data VALUES('keep');";
                await command.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAnyAsync<InvalidOperationException>(() =>
                new SqliteDatabase(path).InitializeAsync(CancellationToken.None));

            await using (var verify = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
            {
                await verify.OpenAsync();
                await using var read = verify.CreateCommand();
                read.CommandText = "SELECT value FROM user_data;";
                Assert.Equal("keep", await read.ExecuteScalarAsync());
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task OutstandingTaskQueueHasAFixedCapacity()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            for (var index = 0; index < SqliteTaskRepository.MaximumOutstandingTasks; index++)
            {
                await repository.CreateSubmissionAsync($"queue-{index}", "queued task", CancellationToken.None);
            }

            await Assert.ThrowsAsync<RuntimeQueueFullException>(() =>
                repository.CreateSubmissionAsync("queue-overflow", "one too many", CancellationToken.None));
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task DatabaseDirectoryAndFileAclGrantCurrentUserAndNoBroadWriteAccess()
    {
        Assert.True(OperatingSystem.IsWindows(), "This ACL test specifically exercises Windows access-control APIs.");
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            PerUserAclVerifier.VerifyDirectory(Path.GetDirectoryName(path)!);
            PerUserAclVerifier.VerifyFile(path);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task LateSubmissionFailureRollsBackAllTaskRows()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await using (var connection = OpenConnection(path))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TRIGGER reject_submit_audit BEFORE INSERT ON AuditEvents
                    WHEN NEW.event_type='task.submitted'
                    BEGIN SELECT RAISE(ABORT, 'test rollback'); END;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var repository = new SqliteTaskRepository(database);
            await Assert.ThrowsAsync<SqliteException>(() =>
                repository.CreateSubmissionAsync("rollback-id", "rollback me", CancellationToken.None));

            await using (var connection = OpenConnection(path))
            {
                await connection.OpenAsync();
                foreach (var table in new[] { "Sessions", "Tasks", "Messages", "Checkpoints", "StateTransitions" })
                {
                    await using var count = connection.CreateCommand();
                    count.CommandText = $"SELECT COUNT(*) FROM {table};";
                    Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
                }
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task DuplicateTaskIdCannotOverwriteExistingTask()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var created = await repository.CreateSubmissionAsync("original-id", "original text", CancellationToken.None);

            await using (var connection = OpenConnection(path))
            {
                await connection.OpenAsync();
                await using var duplicate = connection.CreateCommand();
                duplicate.CommandText = """
                    INSERT INTO Tasks(task_id,session_id,client_submission_id,payload_hash,state,created_utc,updated_utc)
                    SELECT task_id,session_id,'duplicate-submission','duplicate-hash','queued',created_utc,updated_utc
                    FROM Tasks WHERE task_id=$task;
                    """;
                duplicate.Parameters.AddWithValue("$task", created.Task.TaskId);
                await Assert.ThrowsAsync<SqliteException>(() => duplicate.ExecuteNonQueryAsync());
            }

            var unchanged = await repository.GetTaskAsync(created.Task.TaskId, CancellationToken.None);
            Assert.Equal("original-id", unchanged?.ClientSubmissionId);
            Assert.Equal(TaskState.Queued, unchanged?.State);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AuditMetadataDoesNotCopySubmittedBody()
    {
        const string marker = "SENSITIVE-BODY-MARKER";
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            await repository.CreateSubmissionAsync("audit-id", marker, CancellationToken.None);
            await using (var connection = OpenConnection(path))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT details_json FROM AuditEvents WHERE event_type='task.submitted';";
                var details = (string?)await command.ExecuteScalarAsync();
                Assert.NotNull(details);
                Assert.DoesNotContain(marker, details, StringComparison.Ordinal);
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    private static SqliteConnection OpenConnection(string path) => new(
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        }.ToString());

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"rio-test-{Guid.NewGuid():N}", "state.db");

    private static void DeleteTestDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
