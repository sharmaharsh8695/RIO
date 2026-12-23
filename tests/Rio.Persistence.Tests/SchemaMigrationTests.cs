using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Persistence;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class SchemaMigrationTests
{
    private static readonly DateTimeOffset FixedUtc = new(2026, 12, 12, 10, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task EmptyDatabaseIsCreatedDirectlyAtVersionTwo()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            var result = await database.InitializeAsync(CancellationToken.None);

            Assert.True(result.WasMigrated);
            Assert.Equal(0, result.FromVersion);
            Assert.Equal(2, result.ToVersion);
            Assert.Null(result.BackupPath);
            Assert.Equal(2, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Equal("wal", await MigrationTestSupport.ReadJournalModeAsync(path));

            foreach (var table in SchemaV2.Phase4Tables)
            {
                Assert.Equal(0, await MigrationTestSupport.CountAsync(path, table));
            }

            Assert.True(File.Exists(path));
            using var connection = MigrationTestSupport.Open(path);
            await connection.OpenAsync();
            await using var search = connection.CreateCommand();
            search.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type='table' AND name IN ('SearchIndex','SearchTerms');
                """;
            Assert.Equal(1L, Convert.ToInt64(await search.ExecuteScalarAsync()));

            await using var foreignKeys = connection.CreateCommand();
            foreignKeys.CommandText = "PRAGMA foreign_key_check;";
            await using var reader = await foreignKeys.ExecuteReaderAsync();
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
        }
    }

    [Fact]
    public async Task VersionOneDatabaseIsNotModifiedWhenAutoApplyIsDisabled()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);
            var beforeHash = MigrationTestSupport.FileHash(path);

            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = false,
                BackupDirectory = backupDirectory
            });
            var exception = await Assert.ThrowsAsync<MigrationRequiredException>(
                () => database.InitializeAsync(CancellationToken.None));

            Assert.Equal(1, exception.CurrentVersion);
            Assert.Equal(2, exception.SupportedVersion);
            Assert.Equal(1, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Equal(beforeHash, MigrationTestSupport.FileHash(path));
            Assert.False(Directory.Exists(backupDirectory));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 1));
            Assert.DoesNotContain(path, exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task AutoApplyMigrationPreservesHistoryAndCreatesVerifiedBackup()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);

            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            });
            var result = await database.InitializeAsync(CancellationToken.None);

            Assert.True(result.WasMigrated);
            Assert.Equal(1, result.FromVersion);
            Assert.Equal(2, result.ToVersion);
            Assert.NotNull(result.BackupPath);
            Assert.NotNull(result.TableCounts);
            foreach (var (table, count) in baseline.TableCounts)
            {
                Assert.Equal(count, result.TableCounts[table]);
            }
            Assert.True(File.Exists(result.BackupPath));
            Assert.Equal(
                "state-v1-20261212T103000000Z.db",
                Path.GetFileName(result.BackupPath));
            Assert.Equal(2, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 2));

            var backupService = new SqliteBackupService();
            var backupVerification = await backupService.VerifyBackupAsync(
                result.BackupPath, baseline, CancellationToken.None);
            Assert.True(backupVerification.IsValid, string.Join(",", backupVerification.FailedChecks));

            using var connection = MigrationTestSupport.Open(path);
            await connection.OpenAsync();
            await using (var migration = connection.CreateCommand())
            {
                migration.CommandText = """
                    SELECT from_version, to_version, applied_utc, backup_ref, checksum
                    FROM SchemaMigrations WHERE migration_id='v2';
                    """;
                await using var reader = await migration.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(1, reader.GetInt32(0));
                Assert.Equal(2, reader.GetInt32(1));
                Assert.Equal(FixedUtc.ToString("O", CultureInfo.InvariantCulture), reader.GetString(2));
                Assert.Equal(result.BackupPath, reader.GetString(3));
                Assert.Equal(SchemaV2.Checksum, reader.GetString(4));
            }

            foreach (var table in SchemaV2.Phase4Tables.Where(name => name != "SchemaMigrations"))
            {
                await using var count = connection.CreateCommand();
                count.CommandText = $"SELECT COUNT(*) FROM {table};";
                Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            }

            await using (var index = connection.CreateCommand())
            {
                index.CommandText = """
                    SELECT COUNT(*) FROM sqlite_master
                    WHERE type='index' AND name='IX_Tasks_State_CreatedUtc';
                    """;
                Assert.Equal(1L, Convert.ToInt64(await index.ExecuteScalarAsync()));
            }
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task MigratedSchemaAcceptsAwaitingApprovalAndEnforcesAuditEventKey()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            });
            await database.InitializeAsync(CancellationToken.None);

            using var connection = MigrationTestSupport.Open(path);
            await connection.OpenAsync();
            await using (var insert = connection.CreateCommand())
            {
                insert.CommandText = """
                    INSERT INTO Sessions(session_id, created_utc) VALUES ('approval-session','2026-01-01T00:00:00.0000000+00:00');
                    INSERT INTO Tasks(
                        task_id, session_id, client_submission_id, payload_hash, state,
                        created_utc, updated_utc, result_json, error_code, error_message, cancellation_requested)
                    VALUES (
                        'approval-task','approval-session','approval-submission','hash','awaiting_approval',
                        '2026-01-01T00:00:00.0000000+00:00','2026-01-01T00:00:00.0000000+00:00',NULL,NULL,NULL,0);
                    """;
                await insert.ExecuteNonQueryAsync();
            }

            var repository = new SqliteTaskRepository(database);
            var task = await repository.GetTaskAsync("approval-task", CancellationToken.None);
            Assert.Equal(TaskState.AwaitingApproval, task?.State);

            await using (var unknown = connection.CreateCommand())
            {
                unknown.CommandText = """
                    INSERT INTO Tasks(
                        task_id, session_id, client_submission_id, payload_hash, state,
                        created_utc, updated_utc, result_json, error_code, error_message, cancellation_requested)
                    VALUES (
                        'unknown-task','approval-session','unknown-submission','hash','unknown_state',
                        '2026-01-01T00:00:00.0000000+00:00','2026-01-01T00:00:00.0000000+00:00',NULL,NULL,NULL,0);
                    """;
                await Assert.ThrowsAsync<SqliteException>(() => unknown.ExecuteNonQueryAsync());
            }

            await using (var audit = connection.CreateCommand())
            {
                audit.CommandText = """
                    INSERT INTO AuditEvents(event_key, event_type, details_json, created_utc)
                    VALUES ('experience.created:task-00','experience.created','{}','2026-01-01T00:00:00.0000000+00:00');
                    INSERT INTO AuditEvents(event_key, event_type, details_json, created_utc)
                    VALUES (NULL,'diagnostic.one','{}','2026-01-01T00:00:00.0000000+00:00');
                    INSERT INTO AuditEvents(event_key, event_type, details_json, created_utc)
                    VALUES (NULL,'diagnostic.two','{}','2026-01-01T00:00:00.0000000+00:00');
                    """;
                await audit.ExecuteNonQueryAsync();
            }

            await using (var duplicate = connection.CreateCommand())
            {
                duplicate.CommandText = """
                    INSERT INTO AuditEvents(event_key, event_type, details_json, created_utc)
                    VALUES ('experience.created:task-00','experience.created','{}','2026-01-01T00:00:00.0000000+00:00');
                    """;
                await Assert.ThrowsAsync<SqliteException>(() => duplicate.ExecuteNonQueryAsync());
            }
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task UnversionedNonEmptyDatabaseIsRefusedWithoutModification()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using (var connection = MigrationTestSupport.Open(path))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE Legacy(value TEXT NOT NULL);
                    INSERT INTO Legacy(value) VALUES ('unversioned');
                    PRAGMA user_version=0;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            var before = MigrationTestSupport.FileHash(path);
            var exception = await Assert.ThrowsAsync<UnversionedDatabaseException>(
                () => new SqliteDatabase(path).InitializeAsync(CancellationToken.None));

            Assert.Equal(0, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Equal(before, MigrationTestSupport.FileHash(path));
            Assert.DoesNotContain(path, exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
        }
    }

    [Fact]
    public async Task NewerSchemaVersionIsRefusedWithoutModification()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await using (var connection = MigrationTestSupport.Open(path))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA user_version=99;";
                await command.ExecuteNonQueryAsync();
            }

            var exception = await Assert.ThrowsAsync<UnsupportedDatabaseVersionException>(
                () => new SqliteDatabase(path).InitializeAsync(CancellationToken.None));
            Assert.Equal(99, exception.FoundVersion);
            Assert.Equal(2, exception.SupportedVersion);
            Assert.Equal(99, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.DoesNotContain(path, exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
        }
    }

    [Fact]
    public async Task CorruptDatabaseIsRefusedWithoutModification()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "this is not a sqlite database");
            var before = MigrationTestSupport.FileHash(path);

            await Assert.ThrowsAsync<DatabaseUnavailableException>(
                () => new SqliteDatabase(path).InitializeAsync(CancellationToken.None));

            Assert.Equal(before, MigrationTestSupport.FileHash(path));
            Assert.Equal(before, MigrationTestSupport.FileHash(path));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
        }
    }

    [Fact]
    public async Task BusyDatabaseFailsSafelyAndRollsBack()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);

            await using var writer = MigrationTestSupport.Open(path);
            await writer.OpenAsync();
            await using (var lockCommand = writer.CreateCommand())
            {
                lockCommand.CommandText = "BEGIN EXCLUSIVE;";
                await lockCommand.ExecuteNonQueryAsync();
            }

            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            });
            await Assert.ThrowsAnyAsync<InvalidOperationException>(
                () => database.InitializeAsync(CancellationToken.None));

            Assert.Equal(1, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 1));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task RefusedMigrationPreservesDeleteJournalModeAndContents()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(
                path, withRows: true, journalMode: "DELETE");
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);
            var journalMode = await MigrationTestSupport.ReadJournalModeAsync(path);
            Assert.Equal("delete", journalMode);
            var beforeHash = MigrationTestSupport.FileHash(path);

            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = false,
                BackupDirectory = backupDirectory
            });
            await Assert.ThrowsAsync<MigrationRequiredException>(
                () => database.InitializeAsync(CancellationToken.None));

            Assert.Equal(journalMode, await MigrationTestSupport.ReadJournalModeAsync(path));
            Assert.Equal(beforeHash, MigrationTestSupport.FileHash(path));
            Assert.Equal(1, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 1));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task SuccessfulMigrationPreservesDeleteJournalMode()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(
                path, withRows: true, journalMode: "DELETE");
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);
            var journalMode = await MigrationTestSupport.ReadJournalModeAsync(path);
            Assert.Equal("delete", journalMode);

            var database = new SqliteDatabase(new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            });
            var result = await database.InitializeAsync(CancellationToken.None);

            Assert.True(result.WasMigrated);
            Assert.Equal(2, result.ToVersion);
            Assert.Equal(2, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Equal(journalMode, await MigrationTestSupport.ReadJournalModeAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 2));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Theory]
    [InlineData(MigrationStage.BeforeBackup)]
    [InlineData(MigrationStage.AfterBackup)]
    [InlineData(MigrationStage.DuringTasksRebuild)]
    public async Task FailedMigrationPreservesDeleteJournalMode(MigrationStage stage)
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(
                path, withRows: true, journalMode: "DELETE");
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);
            var journalMode = await MigrationTestSupport.ReadJournalModeAsync(path);
            Assert.Equal("delete", journalMode);
            var options = new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            };
            var runner = new SqliteMigrationRunner(options);

            await Assert.ThrowsAsync<DatabaseMigrationFailedException>(() => runner.MigrateAsync(
                new MigrationOptions
                {
                    AutoApply = true,
                    BackupDirectory = backupDirectory,
                    Clock = new FixedClock(FixedUtc),
                    InterruptionHook = (current, _) => current == stage
                        ? throw new InvalidOperationException("injected interruption")
                        : Task.CompletedTask
                },
                CancellationToken.None));

            Assert.Equal(journalMode, await MigrationTestSupport.ReadJournalModeAsync(path));
            Assert.Equal(1, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 1));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Theory]
    [InlineData("DELETE")]
    [InlineData("WAL")]
    public async Task ExistingVersionTwoStartupPreservesJournalMode(string journalMode)
    {
        var path = MigrationTestSupport.NewDatabasePath();
        try
        {
            await new SqliteDatabase(path).InitializeAsync(CancellationToken.None);
            await MigrationTestSupport.SetJournalModeAsync(path, journalMode);
            var expected = await MigrationTestSupport.ReadJournalModeAsync(path);
            Assert.Equal(journalMode.ToLowerInvariant(), expected);

            var result = await new SqliteDatabase(path).InitializeAsync(CancellationToken.None);

            Assert.False(result.WasMigrated);
            Assert.Equal(2, result.FromVersion);
            Assert.Equal(expected, await MigrationTestSupport.ReadJournalModeAsync(path));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
        }
    }

    [Theory]
    [InlineData(MigrationStage.BeforeBackup)]
    [InlineData(MigrationStage.AfterBackup)]
    [InlineData(MigrationStage.DuringTasksRebuild)]
    [InlineData(MigrationStage.BeforeVersionWrite)]
    [InlineData(MigrationStage.AfterVersionWrite)]
    public async Task InterruptionAtAnyStageRollsBackAndCanBeRetried(MigrationStage stage)
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 1);
            var options = new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            };
            var runner = new SqliteMigrationRunner(options);

            await Assert.ThrowsAsync<DatabaseMigrationFailedException>(() => runner.MigrateAsync(
                new MigrationOptions
                {
                    AutoApply = true,
                    BackupDirectory = backupDirectory,
                    Clock = new FixedClock(FixedUtc),
                    InterruptionHook = (current, _) => current == stage
                        ? throw new InvalidOperationException("injected interruption")
                        : Task.CompletedTask
                },
                CancellationToken.None));

            Assert.Equal(1, await MigrationTestSupport.ReadUserVersionAsync(path));
            Assert.Empty(await MigrationTestSupport.VerifyAsync(path, baseline, 1));

            var backupsBeforeRetry = Directory.Exists(backupDirectory)
                ? Directory.GetFiles(backupDirectory, "state-v1-*.db")
                : [];
            if (stage != MigrationStage.BeforeBackup)
            {
                Assert.NotEmpty(backupsBeforeRetry);
            }

            var retried = await runner.MigrateAsync(
                new MigrationOptions
                {
                    AutoApply = true,
                    BackupDirectory = backupDirectory,
                    Clock = new FixedClock(FixedUtc)
                },
                CancellationToken.None);
            Assert.True(retried.WasMigrated);
            Assert.Equal(2, retried.ToVersion);

            var backupsAfterRetry = Directory.GetFiles(backupDirectory, "state-v1-*.db");
            Assert.NotEmpty(backupsAfterRetry);
            foreach (var backup in backupsBeforeRetry)
            {
                Assert.True(File.Exists(backup), "A retained pre-migration backup was deleted.");
            }

            if (stage != MigrationStage.BeforeBackup)
            {
                Assert.Equal(2, backupsAfterRetry.Length);
                Assert.Contains(
                    backupsAfterRetry,
                    backup => Path.GetFileName(backup).EndsWith("-1.db", StringComparison.Ordinal));
            }
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task RepeatedMigrationIsANoOpAndDoesNotDuplicateVersionRecords()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupDirectory = MigrationTestSupport.NewBackupDirectory();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(path);
            var options = new SqliteDatabaseOptions
            {
                DatabasePath = path,
                AutoApplyMigrations = true,
                BackupDirectory = backupDirectory,
                Clock = new FixedClock(FixedUtc)
            };
            var first = await new SqliteDatabase(options).InitializeAsync(CancellationToken.None);
            Assert.True(first.WasMigrated);

            var second = await new SqliteDatabase(options).InitializeAsync(CancellationToken.None);
            Assert.False(second.WasMigrated);
            Assert.Equal(2, second.FromVersion);
            Assert.Equal(2, second.ToVersion);
            Assert.Null(second.BackupPath);
            Assert.Equal(1, await MigrationTestSupport.CountAsync(path, "SchemaMigrations"));
            Assert.Single(Directory.GetFiles(backupDirectory, "state-v1-*.db"));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(backupDirectory);
        }
    }

    [Fact]
    public async Task SearchSchemaUsesFts5WhenAvailableAndTheTermsFallbackOtherwise()
    {
        var ftsPath = MigrationTestSupport.NewDatabasePath();
        var fallbackPath = MigrationTestSupport.NewDatabasePath();
        try
        {
            await MigrationTestSupport.CreateVersion1DatabaseAsync(ftsPath, withRows: false);
            await MigrationTestSupport.CreateVersion1DatabaseAsync(fallbackPath, withRows: false);

            await ApplySearchSchemaAsync(ftsPath, ftsAvailable: true);
            await ApplySearchSchemaAsync(fallbackPath, ftsAvailable: false);

            Assert.True(await TableExistsAsync(ftsPath, "SearchIndex"));
            Assert.False(await TableExistsAsync(ftsPath, "SearchTerms"));
            Assert.False(await TableExistsAsync(fallbackPath, "SearchIndex"));
            Assert.True(await TableExistsAsync(fallbackPath, "SearchTerms"));

            await using var connection = MigrationTestSupport.Open(ftsPath);
            await connection.OpenAsync();
            await using var query = connection.CreateCommand();
            query.CommandText = """
                INSERT INTO SearchIndex(owner_kind, owner_id, body) VALUES ('memory','m1','durable recall');
                SELECT COUNT(*) FROM SearchIndex WHERE SearchIndex MATCH 'recall';
                """;
            Assert.Equal(1L, Convert.ToInt64(await query.ExecuteScalarAsync()));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(ftsPath);
            MigrationTestSupport.DeleteDatabaseDirectory(fallbackPath);
        }
    }

    private static async Task ApplySearchSchemaAsync(string path, bool ftsAvailable)
    {
        await using var connection = MigrationTestSupport.Open(path, foreignKeys: false);
        await connection.OpenAsync();
        await using var transaction = connection.BeginTransaction();
        await SchemaV2.ApplyV1ToV2Async(
            connection, transaction, ftsAvailable, null, CancellationToken.None);
        await transaction.CommitAsync();
    }

    private static async Task<bool> TableExistsAsync(string path, string table)
    {
        await using var connection = MigrationTestSupport.Open(path);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(await command.ExecuteScalarAsync()) != 0;
    }
}
