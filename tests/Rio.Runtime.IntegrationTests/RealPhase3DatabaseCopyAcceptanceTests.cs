using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Rio.Transport.NamedPipes;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

[CollectionDefinition("RealDatabaseAcceptance", DisableParallelization = true)]
public sealed class RealDatabaseAcceptanceCollection
{
}

/// <summary>
/// Runs only when <c>RIO_ACCEPTANCE_SOURCE</c> and <c>RIO_ACCEPTANCE_DIR</c> are set. The source is
/// opened read-only, backed up with the SQLite online backup API, and every migration exercise uses
/// a disposable copy of that verified backup.
/// </summary>
public sealed class RealPhase3DatabaseCopyAcceptanceTests
{
    private const string SourceVariable = "RIO_ACCEPTANCE_SOURCE";
    private const string DirectoryVariable = "RIO_ACCEPTANCE_DIR";

    [RealDatabaseAcceptanceFact]
    [Trait("Category", "RealDatabaseAcceptance")]
    public async Task RealPhase3DatabaseCopyAcceptance()
    {
        Assert.True(OperatingSystem.IsWindows(), "The acceptance procedure requires Windows.");

        var sourcePath = Path.GetFullPath(Environment.GetEnvironmentVariable(SourceVariable)!);
        var acceptanceRoot = Path.GetFullPath(Environment.GetEnvironmentVariable(DirectoryVariable)!);
        Assert.True(File.Exists(sourcePath), "The authorized source database does not exist.");
        Directory.CreateDirectory(acceptanceRoot);

        var runId = DateTimeOffset.UtcNow.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture);
        var runDirectory = Path.Combine(acceptanceRoot, $"run-{runId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(runDirectory);

        var checks = new List<AcceptanceCheck>();
        var service = new SqliteBackupService();
        FileSnapshot? sourceBefore = null;
        FileSnapshot? sourceAfter = null;
        Inventory? sourceInventory = null;
        Inventory? sourceInventoryAfter = null;
        DatabaseBaseline? baseline = null;
        string? verifiedBackupPath = null;
        string? verifiedBackupSha256 = null;
        long verifiedBackupSize = 0;
        var sidecarsBefore = Array.Empty<string>();
        var sidecarsAfter = Array.Empty<string>();
        string? normalPath = null;
        Inventory? normalInventory = null;
        var canMigrate = false;

        async Task RunAsync(string name, Func<Task<string>> action)
        {
            try
            {
                checks.Add(new AcceptanceCheck(name, "pass", await action()));
            }
            catch (Exception exception)
            {
                var frame = exception.StackTrace?
                    .Split('\n')
                    .FirstOrDefault(line => line.Contains("RealPhase3DatabaseCopyAcceptanceTests", StringComparison.Ordinal))
                    ?.Trim();
                checks.Add(new AcceptanceCheck(
                    name,
                    "fail",
                    $"{exception.GetType().Name}: {exception.Message} {frame}"));
            }
        }

        void Blocked(string name, string reason) =>
            checks.Add(new AcceptanceCheck(name, "not-run", reason));

        try
        {
            await RunAsync("source_preflight", async () =>
            {
                sourceBefore = await SnapshotAsync(sourcePath, CancellationToken.None);
                sidecarsBefore = Sidecars(sourcePath);
                var header = await ReadHeaderVersionsAsync(sourcePath, CancellationToken.None);
                var inventory = await ReadInventoryAsync(sourcePath, readOnly: true, CancellationToken.None);
                Assert.Equal(1, inventory.UserVersion);
                Assert.Equal("ok", inventory.Integrity);
                Assert.Equal(0L, inventory.ForeignKeyViolations);
                Assert.Equal(0L, inventory.SchemaMigrationsTableCount);

                sourceInventory = inventory;
                baseline = await CaptureBaselineAsync(sourcePath, CancellationToken.None);
                await WriteBaselineAsync(
                    acceptanceRoot, runId, sourcePath, sourceBefore, header, inventory, baseline, CancellationToken.None);
                canMigrate = true;
                return $"v1; journal={inventory.JournalMode}; tables={inventory.TableCounts["Tasks"]} tasks; " +
                    $"integrity=ok; fk=0";
            });

            if (!canMigrate)
            {
                foreach (var name in AcceptanceNames.All)
                {
                    if (name != "source_preflight")
                    {
                        Blocked(name, "source preflight failed");
                    }
                }
            }
            else
            {
                await RunAsync("verified_online_backup", async () =>
                {
                    verifiedBackupPath = NextFreePath(
                        Path.Combine(acceptanceRoot, $"state-v1-{runId}.db"));
                    var backup = await service.CreateConsistentBackupAsync(
                        sourcePath, verifiedBackupPath, CancellationToken.None);
                    var verification = await service.VerifyBackupAsync(
                        verifiedBackupPath, baseline!, CancellationToken.None);
                    Assert.True(
                        verification.IsValid,
                        $"backup verification failed: {string.Join(",", verification.FailedChecks)}");
                    Assert.Equal(backup.BackupPath, verifiedBackupPath);
                    Assert.Equal(backup.Sha256, await Sha256Async(verifiedBackupPath, CancellationToken.None));
                    Assert.Equal(backup.SizeBytes, new FileInfo(verifiedBackupPath).Length);

                    var backupInventory = await ReadInventoryAsync(
                        verifiedBackupPath, readOnly: false, CancellationToken.None);
                    AssertInventory(backupInventory, baseline!, 1);
                    Assert.Equal(0L, backupInventory.SchemaMigrationsTableCount);
                    verifiedBackupSha256 = backup.Sha256;
                    verifiedBackupSize = backup.SizeBytes;

                    sourceAfter = await SnapshotAsync(sourcePath, CancellationToken.None);
                    AssertSnapshotsEqual(sourceBefore!, sourceAfter);
                    return $"v1; size={backup.SizeBytes}; sha256={backup.Sha256}; verified";
                });

                if (verifiedBackupPath is null)
                {
                    foreach (var name in AcceptanceNames.MigrationChecks)
                    {
                        Blocked(name, "verified backup failed");
                    }

                    foreach (var name in AcceptanceNames.NormalChecks)
                    {
                        Blocked(name, "verified backup failed");
                    }
                }
                else
                {
                    await RunAsync("normal_v1_to_v2_migration", async () =>
                    {
                        normalPath = NewCopy(verifiedBackupPath, runDirectory, "01-normal");
                        var backupDirectory = Path.Combine(runDirectory, "01-normal", "backups");
                        var before = await ReadInventoryAsync(normalPath, readOnly: false, CancellationToken.None);
                        var result = await new SqliteDatabase(new SqliteDatabaseOptions
                        {
                            DatabasePath = normalPath,
                            AutoApplyMigrations = true,
                            BackupDirectory = backupDirectory
                        }).InitializeAsync(CancellationToken.None);
                        Assert.True(result.WasMigrated);
                        Assert.Equal(1, result.FromVersion);
                        Assert.Equal(2, result.ToVersion);
                        Assert.NotNull(result.BackupPath);
                        Assert.True(File.Exists(result.BackupPath));
                        Assert.NotNull(result.TableCounts);

                        normalInventory = await ReadInventoryAsync(normalPath, readOnly: false, CancellationToken.None);
                        AssertInventory(normalInventory, baseline!, 2);
                        Assert.Equal(before.JournalMode, normalInventory.JournalMode);

                        var backupVerification = await service.VerifyBackupAsync(
                            result.BackupPath!, baseline!, CancellationToken.None);
                        Assert.True(backupVerification.IsValid);
                        return $"v1->v2; backup={Path.GetFileName(result.BackupPath)}; " +
                            $"journal={normalInventory.JournalMode}; counts preserved";
                    });

                    if (normalPath is null || normalInventory is null)
                    {
                        foreach (var name in AcceptanceNames.NormalChecks)
                        {
                            Blocked(name, "normal migration failed");
                        }
                    }
                    else
                    {
                        await RunAsync("data_and_identifier_preservation", async () =>
                        {
                            AssertInventory(normalInventory!, baseline!, 2);
                            foreach (var table in DatabaseInventory.Phase1Tables)
                            {
                                Assert.Equal(baseline!.TableCounts[table], normalInventory!.TableCounts[table]);
                            }

                            return "all Phase 1 table counts and key-column hashes match the source";
                        });

                        await RunAsync("task_states_and_child_relationships", async () =>
                        {
                            AssertStringIntMapsEqual(baseline!.TaskStates, normalInventory!.TaskStates);
                            AssertStringIntMapsEqual(
                                sourceInventory!.StepStatuses, normalInventory.StepStatuses);
                            foreach (var (table, count) in normalInventory.OrphanCounts)
                            {
                                Assert.Equal(0L, count);
                                Assert.True(
                                    count == 0,
                                    $"{table} contains child rows without a parent");
                            }

                            Assert.All(normalInventory.TaskStates.Keys, state =>
                                Assert.Contains(state, new[]
                                {
                                    "queued", "running", "awaiting_approval", "cancel_requested", "succeeded",
                                    "failed", "canceled", "interrupted", "needs_review"
                                }));
                            return "task states, step statuses and child references preserved";
                        });

                        await RunAsync("checkpoint_and_audit_preservation", async () =>
                        {
                            Assert.Equal(sourceInventory!.CheckpointCount, normalInventory!.CheckpointCount);
                            Assert.True(normalInventory.CheckpointsParseable);
                            Assert.Equal(sourceInventory.AuditEventCount, normalInventory.AuditEventCount);
                            Assert.Equal(
                                baseline!.KeyHashes["Checkpoints"], normalInventory.KeyHashes["Checkpoints"]);
                            Assert.Equal(
                                baseline.KeyHashes["AuditEvents"], normalInventory.KeyHashes["AuditEvents"]);
                            return $"checkpoints={normalInventory.CheckpointCount}; " +
                                $"auditEvents={normalInventory.AuditEventCount}; JSON parseable";
                        });

                        await RunAsync("foreign_key_integrity", async () =>
                        {
                            Assert.Equal(0L, normalInventory!.ForeignKeyViolations);
                            Assert.Equal("ok", normalInventory.Integrity);
                            foreach (var (table, count) in normalInventory.OrphanCounts)
                            {
                                Assert.Equal(0L, count);
                            }

                            return "PRAGMA foreign_key_check empty; integrity=ok";
                        });

                        await RunAsync("schema_and_migration_audit", async () =>
                        {
                            Assert.Equal(2, normalInventory!.UserVersion);
                            Assert.Equal(1L, normalInventory.SchemaMigrationsTableCount);
                            Assert.Equal(1L, normalInventory.SchemaMigrationRows);
                            var rows = await ReadMigrationRowsAsync(normalPath!, CancellationToken.None);
                            var row = Assert.Single(rows);
                            Assert.Equal("v2", row.MigrationId);
                            Assert.Equal(1, row.FromVersion);
                            Assert.Equal(2, row.ToVersion);
                            Assert.Equal(SchemaV2.Checksum, row.Checksum);

                            var tasksSql = await ReadSchemaSqlAsync(normalPath!, "table", "Tasks");
                            Assert.Contains("awaiting_approval", tasksSql, StringComparison.Ordinal);
                            var indexSql = await ReadSchemaSqlAsync(
                                normalPath!, "index", "UX_AuditEvents_EventKey");
                            Assert.Contains("event_key", indexSql, StringComparison.OrdinalIgnoreCase);
                            Assert.Contains("WHERE event_key IS NOT NULL", indexSql, StringComparison.OrdinalIgnoreCase);

                            foreach (var (table, count) in normalInventory.Phase4TableCounts)
                            {
                                if (table == "SchemaMigrations")
                                {
                                    Assert.Equal(1L, count);
                                }
                                else
                                {
                                    Assert.Equal(0L, count);
                                }
                            }

                            return "user_version=2; v2 audit record and checksum match; schema additions present";
                        });

                        await RunAsync("repeated_invocation_idempotency", async () =>
                        {
                            var backupDirectory = Path.Combine(runDirectory, "01-normal", "backups");
                            var backupsBefore = Directory.GetFiles(backupDirectory, "state-v1-*.db").Length;
                            var countsBefore = normalInventory!.TableCounts.ToDictionary(
                                pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                            var result = await new SqliteDatabase(new SqliteDatabaseOptions
                            {
                                DatabasePath = normalPath!,
                                AutoApplyMigrations = true,
                                BackupDirectory = backupDirectory
                            }).InitializeAsync(CancellationToken.None);
                            Assert.False(result.WasMigrated);
                            Assert.Equal(2, result.FromVersion);
                            Assert.Equal(2, result.ToVersion);
                            Assert.Null(result.BackupPath);

                            var after = await ReadInventoryAsync(
                                normalPath!, readOnly: false, CancellationToken.None);
                            Assert.Equal(1L, after.SchemaMigrationRows);
                            AssertStringLongMapsEqual(countsBefore, after.TableCounts);
                            Assert.Equal(
                                backupsBefore,
                                Directory.GetFiles(backupDirectory, "state-v1-*.db").Length);
                            Assert.Equal(normalInventory.JournalMode, after.JournalMode);
                            return "second invocation was a no-op; counts, version record and backup set unchanged";
                        });
                    }

                    await RunAsync("interruption_before_migration", async () =>
                        await RunInterruptionAsync(
                            verifiedBackupPath,
                            runDirectory,
                            "08-before-backup",
                            MigrationStage.BeforeBackup,
                            expectBackup: false,
                            baseline!,
                            service));

                    await RunAsync("interruption_after_backup", async () =>
                        await RunInterruptionAsync(
                            verifiedBackupPath,
                            runDirectory,
                            "09-after-backup",
                            MigrationStage.AfterBackup,
                            expectBackup: true,
                            baseline!,
                            service));

                    await RunAsync("interruption_during_tasks_rebuild", async () =>
                        await RunInterruptionAsync(
                            verifiedBackupPath,
                            runDirectory,
                            "09-tasks-rebuild",
                            MigrationStage.DuringTasksRebuild,
                            expectBackup: true,
                            baseline!,
                            service));

                    await RunAsync("interruption_before_version_update", async () =>
                        await RunInterruptionAsync(
                            verifiedBackupPath,
                            runDirectory,
                            "10-before-version",
                            MigrationStage.BeforeVersionWrite,
                            expectBackup: true,
                            baseline!,
                            service));

                    await RunAsync("interruption_after_version_update", async () =>
                        await RunInterruptionAsync(
                            verifiedBackupPath,
                            runDirectory,
                            "11-after-version",
                            MigrationStage.AfterVersionWrite,
                            expectBackup: true,
                            baseline!,
                            service));

                    await RunAsync("rollback_restore_and_retry", async () =>
                    {
                        var path = NewCopy(verifiedBackupPath, runDirectory, "12-rollback-retry");
                        var backupDirectory = Path.Combine(runDirectory, "12-rollback-retry", "backups");
                        var options = new SqliteDatabaseOptions
                        {
                            DatabasePath = path,
                            AutoApplyMigrations = true,
                            BackupDirectory = backupDirectory
                        };
                        var runner = new SqliteMigrationRunner(options);
                        await Assert.ThrowsAsync<DatabaseMigrationFailedException>(() =>
                            runner.MigrateAsync(
                                new MigrationOptions
                                {
                                    AutoApply = true,
                                    BackupDirectory = backupDirectory,
                                    InterruptionHook = (stage, _) => stage == MigrationStage.DuringTasksRebuild
                                        ? throw new InvalidOperationException("acceptance interruption")
                                        : Task.CompletedTask
                                },
                                CancellationToken.None));

                        await AssertInventoryFileAsync(path, baseline!, 1, CancellationToken.None);
                        File.Delete(path);
                        File.Copy(verifiedBackupPath, path, overwrite: false);
                        await AssertInventoryFileAsync(path, baseline!, 1, CancellationToken.None);

                        var retried = await new SqliteDatabase(options).InitializeAsync(CancellationToken.None);
                        Assert.True(retried.WasMigrated);
                        await AssertInventoryFileAsync(path, baseline!, 2, CancellationToken.None);
                        return "interrupted transaction rolled back; verified backup restored; retry succeeded";
                    });

                    await RunAsync("restore_from_verified_backup", async () =>
                    {
                        var path = NewCopy(verifiedBackupPath, runDirectory, "13-restore");
                        await AssertInventoryFileAsync(path, baseline!, 1, CancellationToken.None);
                        Assert.Equal(
                            verifiedBackupSha256,
                            await Sha256Async(path, CancellationToken.None));
                        Assert.Equal(verifiedBackupSize, new FileInfo(path).Length);
                        return "restored copy matches the verified backup hash, size and v1 inventory";
                    });

                    await RunAsync("stopped_host_file_copy_fallback", async () =>
                    {
                        // No concurrent writer. The database is left in WAL mode with committed frames
                        // still in state.db-wal; only the main file and -wal are copied, never -shm.
                        var source = NewCopy(verifiedBackupPath, runDirectory, "17-fallback");
                        await SetJournalModeAsync(source, "WAL", CancellationToken.None);
                        var copyDirectory = Path.Combine(runDirectory, "17-fallback-copy");
                        Directory.CreateDirectory(copyDirectory);
                        var copy = Path.Combine(copyDirectory, "state.db");

                        await using (var writer = Open(source, readOnly: false))
                        {
                            await writer.OpenAsync(CancellationToken.None);
                            await ExecuteNonQueryAsync(
                                writer, "PRAGMA wal_autocheckpoint=0;", CancellationToken.None);
                            await ExecuteNonQueryAsync(
                                writer,
                                "INSERT INTO Sessions (session_id, created_utc) " +
                                "VALUES ('acceptance-fallback', '2026-12-12T00:00:00.0000000Z');",
                                CancellationToken.None);

                            var wal = source + "-wal";
                            Assert.True(File.Exists(wal), "The WAL file was not created.");
                            Assert.True(new FileInfo(wal).Length > 0, "The WAL file is empty.");

                            File.Copy(source, copy, overwrite: false);
                            File.Copy(wal, copy + "-wal", overwrite: false);
                            Assert.False(File.Exists(copy + "-shm"));

                            var inventory = await ReadInventoryAsync(
                                copy, readOnly: false, CancellationToken.None);
                            Assert.Equal(1, inventory.UserVersion);
                            Assert.Equal("ok", inventory.Integrity);
                            Assert.Equal(0L, inventory.ForeignKeyViolations);
                            Assert.Equal(0L, inventory.SchemaMigrationsTableCount);
                            Assert.True(inventory.CheckpointsParseable);
                            Assert.Equal(
                                baseline!.TableCounts["Sessions"] + 1, inventory.TableCounts["Sessions"]);
                            foreach (var table in DatabaseInventory.Phase1Tables)
                            {
                                if (table != "Sessions")
                                {
                                    Assert.Equal(
                                        baseline.TableCounts[table], inventory.TableCounts[table]);
                                }
                            }

                            AssertStringIntMapsEqual(baseline.TaskStates, inventory.TaskStates);
                            foreach (var (name, hash) in baseline.KeyHashes)
                            {
                                if (name != "Sessions")
                                {
                                    Assert.Equal(hash, inventory.KeyHashes[name]);
                                }
                            }

                            var migrated = await new SqliteDatabase(new SqliteDatabaseOptions
                            {
                                DatabasePath = copy,
                                AutoApplyMigrations = true,
                                BackupDirectory = Path.Combine(copyDirectory, "backups")
                            }).InitializeAsync(CancellationToken.None);
                            Assert.True(migrated.WasMigrated);
                            var after = await ReadInventoryAsync(
                                copy, readOnly: false, CancellationToken.None);
                            Assert.Equal(2, after.UserVersion);
                            Assert.Equal("ok", after.Integrity);
                            Assert.Equal(0L, after.ForeignKeyViolations);
                            Assert.Equal(1L, after.SchemaMigrationRows);
                            Assert.Equal(
                                baseline.TableCounts["Sessions"] + 1, after.TableCounts["Sessions"]);
                            AssertStringIntMapsEqual(baseline.TaskStates, after.TaskStates);
                            Assert.Equal("wal", after.JournalMode);
                        }

                        return "main file + non-empty -wal copied without -shm; v1 checks passed and " +
                            "the copy migrated to v2";
                    });

                    await RunAsync("v1_ipc_compatibility", async () =>
                    {
                        var path = NewCopy(verifiedBackupPath, runDirectory, "14-ipc");
                        var backupDirectory = Path.Combine(runDirectory, "14-ipc", "backups");
                        await new SqliteDatabase(new SqliteDatabaseOptions
                        {
                            DatabasePath = path,
                            AutoApplyMigrations = true,
                            BackupDirectory = backupDirectory
                        }).InitializeAsync(CancellationToken.None);
                        await AssertInventoryFileAsync(path, baseline!, 2, CancellationToken.None);

                        await using var fake = new BlockingOllama();
                        await fake.StartAsync();
                        var runtimeDll = FindRuntimeAssembly();
                        using var host = StartHost(runtimeDll, path, fake.Endpoint, backupDirectory);
                        try
                        {
                            await WaitForHealthAsync();
                            var health = await SendAsync(Protocol.Health, new { });
                            Assert.Equal("ok", health.Status);
                            Assert.Equal(Protocol.Version, health.Result!.Value.GetProperty("protocolVersion").GetInt32());
                            var operations = health.Result.Value.GetProperty("supportedOperations")
                                .EnumerateArray()
                                .Select(item => item.GetString()!)
                                .ToArray();
                            Assert.Equal(Protocol.SupportedOperations, operations);

                            var submitted = await SendAsync(
                                Protocol.SubmitText,
                                new SubmitTextRequest(Guid.NewGuid().ToString("N"), "Acceptance smoke test."));
                            Assert.Equal("ok", submitted.Status);
                            var taskId = submitted.Result!.Value.GetProperty("taskId").GetString()!;
                            await fake.GenerationStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

                            var running = await WaitForTaskStateAsync(taskId, "running");
                            Assert.Equal("running", running);
                            var cancelled = await SendAsync(
                                Protocol.CancelTask, new CancelTaskRequest(taskId));
                            Assert.Equal("ok", cancelled.Status);
                            Assert.Equal(
                                "requested",
                                cancelled.Result!.Value.GetProperty("cancellation").GetString());
                            var terminal = await WaitForTerminalAsync(taskId);
                            Assert.Contains(terminal, new[] { "cancel_requested", "canceled" });
                        }
                        finally
                        {
                            await KillHostAsync(host);
                        }

                        var afterIpc = await ReadInventoryAsync(
                            path, readOnly: false, CancellationToken.None);
                        Assert.Equal(2, afterIpc.UserVersion);
                        Assert.Equal("ok", afterIpc.Integrity);
                        Assert.Equal(0L, afterIpc.ForeignKeyViolations);
                        Assert.Equal(1L, afterIpc.SchemaMigrationRows);
                        Assert.Equal(baseline!.TableCounts["Tasks"] + 1, afterIpc.TableCounts["Tasks"]);
                        Assert.True(afterIpc.CheckpointsParseable);

                        var newer = NewCopy(verifiedBackupPath, runDirectory, "14-newer-version");
                        await using (var connection = OpenReadWrite(newer))
                        {
                            await connection.OpenAsync(CancellationToken.None);
                            await using var command = connection.CreateCommand();
                            command.CommandText = "PRAGMA user_version=99;";
                            await command.ExecuteNonQueryAsync(CancellationToken.None);
                        }

                        var newerHash = await Sha256Async(newer, CancellationToken.None);
                        var refusal = await RunHostToExitAsync(
                            runtimeDll, newer, backupDirectory, TimeSpan.FromSeconds(20));
                        Assert.Equal(3, refusal.ExitCode);
                        Assert.Contains("database_version_unsupported", refusal.StandardError, StringComparison.Ordinal);
                        Assert.DoesNotContain(newer, refusal.StandardError, StringComparison.OrdinalIgnoreCase);
                        Assert.Equal(newerHash, await Sha256Async(newer, CancellationToken.None));
                        return "health/submit/get/cancel worked; newer user_version was refused without modification";
                    });

                    await RunAsync("journal_mode_preservation", async () =>
                    {
                        var deleteCopy = NewCopy(verifiedBackupPath, runDirectory, "15-delete");
                        Assert.Equal("delete", await ReadJournalModeAsync(deleteCopy, CancellationToken.None));
                        await new SqliteDatabase(new SqliteDatabaseOptions
                        {
                            DatabasePath = deleteCopy,
                            AutoApplyMigrations = true,
                            BackupDirectory = Path.Combine(runDirectory, "15-delete", "backups")
                        }).InitializeAsync(CancellationToken.None);
                        Assert.Equal("delete", await ReadJournalModeAsync(deleteCopy, CancellationToken.None));

                        var walCopy = NewCopy(verifiedBackupPath, runDirectory, "15-wal");
                        await SetJournalModeAsync(walCopy, "WAL", CancellationToken.None);
                        await new SqliteDatabase(new SqliteDatabaseOptions
                        {
                            DatabasePath = walCopy,
                            AutoApplyMigrations = true,
                            BackupDirectory = Path.Combine(runDirectory, "15-wal", "backups")
                        }).InitializeAsync(CancellationToken.None);
                        Assert.Equal("wal", await ReadJournalModeAsync(walCopy, CancellationToken.None));

                        var interruptedWal = NewCopy(verifiedBackupPath, runDirectory, "15-wal-interrupt");
                        await SetJournalModeAsync(interruptedWal, "WAL", CancellationToken.None);
                        var runner = new SqliteMigrationRunner(new SqliteDatabaseOptions
                        {
                            DatabasePath = interruptedWal,
                            AutoApplyMigrations = true,
                            BackupDirectory = Path.Combine(runDirectory, "15-wal-interrupt", "backups")
                        });
                        await Assert.ThrowsAsync<DatabaseMigrationFailedException>(() =>
                            runner.MigrateAsync(
                                new MigrationOptions
                                {
                                    AutoApply = true,
                                    BackupDirectory = Path.Combine(runDirectory, "15-wal-interrupt", "backups"),
                                    InterruptionHook = (stage, _) => stage == MigrationStage.BeforeBackup
                                        ? throw new InvalidOperationException("acceptance interruption")
                                        : Task.CompletedTask
                                },
                                CancellationToken.None));
                        Assert.Equal("wal", await ReadJournalModeAsync(interruptedWal, CancellationToken.None));
                        await AssertInventoryFileAsync(interruptedWal, baseline!, 1, CancellationToken.None);
                        return "DELETE and WAL preserved across success, startup and interruption";
                    });

                    await RunAsync("backup_verification_and_no_overwrite", async () =>
                    {
                        var source = NewCopy(verifiedBackupPath, runDirectory, "16-source");
                        var destination = Path.Combine(runDirectory, "16-source", "no-overwrite.db");
                        var first = await service.CreateConsistentBackupAsync(
                            source, destination, CancellationToken.None);
                        var firstHash = await Sha256Async(destination, CancellationToken.None);
                        var verification = await service.VerifyBackupAsync(
                            destination, baseline!, CancellationToken.None);
                        Assert.True(verification.IsValid);
                        Assert.False(File.Exists(destination + "-shm"));
                        Assert.False(File.Exists(destination + "-wal"));

                        await Assert.ThrowsAsync<InvalidOperationException>(() =>
                            service.CreateConsistentBackupAsync(source, destination, CancellationToken.None));
                        Assert.Equal(firstHash, await Sha256Async(destination, CancellationToken.None));
                        Assert.Equal(first.SizeBytes, new FileInfo(destination).Length);
                        Assert.DoesNotContain(
                            Directory.GetFiles(Path.GetDirectoryName(destination)!),
                            file => Path.GetFileName(file).Contains(".partial-", StringComparison.Ordinal));
                        return $"verified; existing backup preserved; sha256={firstHash[..16]}…";
                    });
                }

                await RunAsync("source_preservation", async () =>
                {
                    sourceAfter = await SnapshotAsync(sourcePath, CancellationToken.None);
                    AssertSnapshotsEqual(sourceBefore!, sourceAfter);
                    sourceInventoryAfter = await ReadInventoryAsync(
                        sourcePath, readOnly: true, CancellationToken.None);
                    Assert.Equal(1, sourceInventoryAfter.UserVersion);
                    Assert.Equal("ok", sourceInventoryAfter.Integrity);
                    Assert.Equal(0L, sourceInventoryAfter.ForeignKeyViolations);
                    Assert.Equal(0L, sourceInventoryAfter.SchemaMigrationsTableCount);
                    Assert.Equal(0L, sourceInventoryAfter.SchemaMigrationRows);
                    AssertInventory(sourceInventoryAfter, baseline!, 1);
                    sidecarsAfter = Sidecars(sourcePath);
                    foreach (var sidecar in sidecarsAfter.Except(sidecarsBefore, StringComparer.Ordinal))
                    {
                        // A read-only open of a WAL database may create the shared-memory index and an
                        // empty WAL. A non-empty WAL would indicate an unexpected write.
                        Assert.False(
                            sidecar.EndsWith("-wal", StringComparison.Ordinal) &&
                            new FileInfo(sidecar).Length > 0,
                            "A non-empty WAL appeared beside the read-only source.");
                    }

                    return "sha256/mtime unchanged; v1 inventory unchanged; sidecars=" +
                        string.Join(",", sidecarsAfter.Select(Path.GetFileName));
                });
            }
        }
        finally
        {
            sidecarsAfter = Sidecars(sourcePath);
            var summary = new AcceptanceSummary(
                DateTimeOffset.UtcNow,
                sourcePath,
                acceptanceRoot,
                runDirectory,
                sourceBefore,
                sourceAfter,
                sourceInventory,
                sourceInventoryAfter,
                verifiedBackupPath,
                verifiedBackupSha256,
                verifiedBackupSize,
                sidecarsBefore.Select(Path.GetFileName).OfType<string>().ToArray(),
                sidecarsAfter.Select(Path.GetFileName).OfType<string>().ToArray(),
                SidecarSizes: sidecarsAfter
                    .Select(path => $"{Path.GetFileName(path)}:{new FileInfo(path).Length}")
                    .ToArray(),
                checks);
            await WriteSummaryAsync(acceptanceRoot, runId, summary, CancellationToken.None);
        }

        var failures = checks.Where(check => check.Status == "fail").ToArray();
        Assert.True(
            failures.Length == 0,
            $"Acceptance checks failed: {string.Join(", ", failures.Select(check => check.Name))}. " +
            $"See {acceptanceRoot}.");
    }

    private static async Task<string> RunInterruptionAsync(
        string verifiedBackupPath,
        string runDirectory,
        string label,
        MigrationStage stage,
        bool expectBackup,
        DatabaseBaseline baseline,
        IBackupService backupService)
    {
        var path = NewCopy(verifiedBackupPath, runDirectory, label);
        var backupDirectory = Path.Combine(runDirectory, label, "backups");
        var beforeMode = await ReadJournalModeAsync(path, CancellationToken.None);
        var options = new SqliteDatabaseOptions
        {
            DatabasePath = path,
            AutoApplyMigrations = true,
            BackupDirectory = backupDirectory
        };
        var runner = new SqliteMigrationRunner(options);
        await Assert.ThrowsAsync<DatabaseMigrationFailedException>(() =>
            runner.MigrateAsync(
                new MigrationOptions
                {
                    AutoApply = true,
                    BackupDirectory = backupDirectory,
                    InterruptionHook = (current, _) => current == stage
                        ? throw new InvalidOperationException("acceptance interruption")
                        : Task.CompletedTask
                },
                CancellationToken.None));

        await AssertInventoryFileAsync(path, baseline, 1, CancellationToken.None);
        Assert.Equal(beforeMode, await ReadJournalModeAsync(path, CancellationToken.None));
        var backups = Directory.Exists(backupDirectory)
            ? Directory.GetFiles(backupDirectory, "state-v1-*.db")
            : [];
        if (expectBackup)
        {
            Assert.NotEmpty(backups);
            foreach (var backup in backups)
            {
                var verification = await backupService.VerifyBackupAsync(
                    backup, baseline, CancellationToken.None);
                Assert.True(verification.IsValid);
            }
        }
        else
        {
            Assert.Empty(backups);
        }

        Assert.DoesNotContain(
            Directory.Exists(backupDirectory) ? Directory.GetFiles(backupDirectory) : [],
            file => Path.GetFileName(file).Contains(".partial-", StringComparison.Ordinal));

        var retried = await new SqliteDatabase(options).InitializeAsync(CancellationToken.None);
        Assert.True(retried.WasMigrated);
        Assert.Equal(2, retried.ToVersion);
        await AssertInventoryFileAsync(path, baseline, 2, CancellationToken.None);
        foreach (var backup in backups)
        {
            Assert.True(File.Exists(backup), "A pre-interruption backup was deleted.");
        }

        return $"{stage}: rollback verified; retry migrated; backups retained={backups.Length}";
    }

    private static async Task AssertInventoryFileAsync(
        string path,
        DatabaseBaseline baseline,
        int expectedVersion,
        CancellationToken cancellationToken)
    {
        var inventory = await ReadInventoryAsync(path, readOnly: false, cancellationToken);
        AssertInventory(inventory, baseline, expectedVersion);
    }

    private static void AssertInventory(
        Inventory inventory,
        DatabaseBaseline baseline,
        int expectedVersion)
    {
        Assert.Equal(expectedVersion, inventory.UserVersion);
        Assert.Equal("ok", inventory.Integrity);
        Assert.Equal(0L, inventory.ForeignKeyViolations);
        AssertStringLongMapsEqual(baseline.TableCounts, inventory.TableCounts);
        AssertStringIntMapsEqual(baseline.TaskStates, inventory.TaskStates);
        Assert.True(inventory.CheckpointsParseable);
        foreach (var (name, hash) in baseline.KeyHashes)
        {
            Assert.Equal(hash, inventory.KeyHashes[name]);
        }

        Assert.Equal(0L, inventory.OrphanCounts["Messages"]);
        Assert.Equal(0L, inventory.OrphanCounts["TaskSteps"]);
        Assert.Equal(0L, inventory.OrphanCounts["Checkpoints"]);
        Assert.Equal(0L, inventory.OrphanCounts["StateTransitions"]);
        Assert.Equal(0L, inventory.OrphanCounts["AuditEvents"]);
        Assert.Equal(baseline.TableCounts["Checkpoints"], inventory.CheckpointCount);
        Assert.Equal(baseline.TableCounts["AuditEvents"], inventory.AuditEventCount);

        if (expectedVersion == 1)
        {
            Assert.Equal(0L, inventory.SchemaMigrationsTableCount);
            Assert.Equal(0L, inventory.SchemaMigrationRows);
        }
        else
        {
            Assert.Equal(1L, inventory.SchemaMigrationsTableCount);
            Assert.Equal(1L, inventory.SchemaMigrationRows);
        }
    }

    private static async Task<Inventory> ReadInventoryAsync(
        string path,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        await using var connection = Open(path, readOnly);
        await connection.OpenAsync(cancellationToken);

        var version = Convert.ToInt32(
            await ScalarAsync(connection, "PRAGMA user_version;", cancellationToken),
            CultureInfo.InvariantCulture);
        var journalMode = Convert.ToString(
            await ScalarAsync(connection, "PRAGMA journal_mode;", cancellationToken),
            CultureInfo.InvariantCulture)!.ToLowerInvariant();
        var integrity = Convert.ToString(
            await ScalarAsync(connection, "PRAGMA integrity_check;", cancellationToken),
            CultureInfo.InvariantCulture)!;
        var foreignKeyViolations = await CountRowsAsync(
            connection, "PRAGMA foreign_key_check;", cancellationToken);

        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in DatabaseInventory.Phase1Tables)
        {
            counts[table] = await CountRowsAsync(
                connection, $"SELECT COUNT(*) FROM {table};", cancellationToken);
        }

        var states = await ReadStringIntMapAsync(
            connection, "SELECT state, COUNT(*) FROM Tasks GROUP BY state ORDER BY state;", cancellationToken);
        var stepStatuses = await ReadStringIntMapAsync(
            connection, "SELECT status, COUNT(*) FROM TaskSteps GROUP BY status ORDER BY status;",
            cancellationToken);

        var checkpointCount = await CountRowsAsync(
            connection, "SELECT COUNT(*) FROM Checkpoints;", cancellationToken);
        var checkpointsParseable = true;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT checkpoint_json FROM Checkpoints;";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                try
                {
                    using var _ = JsonDocument.Parse(reader.GetString(0));
                }
                catch (JsonException)
                {
                    checkpointsParseable = false;
                    break;
                }
            }
        }

        var auditCount = await CountRowsAsync(
            connection, "SELECT COUNT(*) FROM AuditEvents;", cancellationToken);
        var schemaMigrationsTableCount = await CountRowsAsync(
            connection,
            "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='SchemaMigrations';",
            cancellationToken);
        var schemaMigrationRows = schemaMigrationsTableCount == 0
            ? 0
            : await CountRowsAsync(connection, "SELECT COUNT(*) FROM SchemaMigrations;", cancellationToken);

        var phase4Counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in SchemaV2.Phase4Tables)
        {
            phase4Counts[table] = await TableExistsAsync(connection, table, cancellationToken)
                ? await CountRowsAsync(connection, $"SELECT COUNT(*) FROM {table};", cancellationToken)
                : 0;
        }

        var orphans = new Dictionary<string, long>(StringComparer.Ordinal)
        {
            ["Messages"] = await CountRowsAsync(
                connection,
                "SELECT COUNT(*) FROM Messages m LEFT JOIN Tasks t ON m.task_id = t.task_id " +
                "WHERE t.task_id IS NULL;",
                cancellationToken),
            ["TaskSteps"] = await CountRowsAsync(
                connection,
                "SELECT COUNT(*) FROM TaskSteps s LEFT JOIN Tasks t ON s.task_id = t.task_id " +
                "WHERE t.task_id IS NULL;",
                cancellationToken),
            ["Checkpoints"] = await CountRowsAsync(
                connection,
                "SELECT COUNT(*) FROM Checkpoints c LEFT JOIN Tasks t ON c.task_id = t.task_id " +
                "WHERE t.task_id IS NULL;",
                cancellationToken),
            ["StateTransitions"] = await CountRowsAsync(
                connection,
                "SELECT COUNT(*) FROM StateTransitions s LEFT JOIN Tasks t ON s.task_id = t.task_id " +
                "WHERE t.task_id IS NULL;",
                cancellationToken),
            ["AuditEvents"] = await CountRowsAsync(
                connection,
                "SELECT COUNT(*) FROM AuditEvents a LEFT JOIN Tasks t ON a.task_id = t.task_id " +
                "WHERE a.task_id IS NOT NULL AND t.task_id IS NULL;",
                cancellationToken)
        };

        var baseline = await DatabaseInventory.CaptureAsync(connection, null, version, cancellationToken);
        return new Inventory(
            version,
            journalMode,
            integrity,
            foreignKeyViolations,
            counts,
            states,
            stepStatuses,
            checkpointCount,
            checkpointsParseable,
            auditCount,
            schemaMigrationsTableCount,
            schemaMigrationRows,
            phase4Counts,
            orphans,
            baseline.KeyHashes);
    }

    private static async Task<DatabaseBaseline> CaptureBaselineAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var connection = Open(path, readOnly: true);
        await connection.OpenAsync(cancellationToken);
        var version = Convert.ToInt32(
            await ScalarAsync(connection, "PRAGMA user_version;", cancellationToken),
            CultureInfo.InvariantCulture);
        return await DatabaseInventory.CaptureAsync(connection, null, version, cancellationToken);
    }

    private static SqliteConnection Open(string path, bool readOnly) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = false,
            DefaultTimeout = 5
        }.ToString());

    private static SqliteConnection OpenReadWrite(string path) => Open(path, readOnly: false);

    private static async Task<object?> ScalarAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(cancellationToken);
    }

    private static async Task<long> CountRowsAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken) =>
        Convert.ToInt64(
            await ScalarAsync(connection, sql, cancellationToken),
            CultureInfo.InvariantCulture);

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Dictionary<string, int>> ReadStringIntMapAsync(
        SqliteConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result[reader.GetString(0)] = reader.GetInt32(1);
        }

        return result;
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        string table,
        CancellationToken cancellationToken) =>
        await CountRowsAsync(
            connection,
            $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}';",
            cancellationToken) != 0;

    private static async Task<IReadOnlyList<MigrationRow>> ReadMigrationRowsAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var rows = new List<MigrationRow>();
        await using var connection = Open(path, readOnly: true);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT migration_id, from_version, to_version, checksum FROM SchemaMigrations ORDER BY migration_id;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new MigrationRow(
                reader.GetString(0), reader.GetInt32(1), reader.GetInt32(2), reader.GetString(3)));
        }

        return rows;
    }

    private static async Task<string> ReadSchemaSqlAsync(
        string path,
        string type,
        string name,
        CancellationToken cancellationToken = default)
    {
        await using var connection = Open(path, readOnly: true);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT sql FROM sqlite_master WHERE type=$type AND name=$name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture)
            ?? string.Empty;
    }

    private static async Task<string> ReadJournalModeAsync(
        string path,
        CancellationToken cancellationToken)
    {
        await using var connection = Open(path, readOnly: false);
        await connection.OpenAsync(cancellationToken);
        return Convert.ToString(
            await ScalarAsync(connection, "PRAGMA journal_mode;", cancellationToken),
            CultureInfo.InvariantCulture)!.ToLowerInvariant();
    }

    private static async Task SetJournalModeAsync(
        string path,
        string mode,
        CancellationToken cancellationToken)
    {
        await using var connection = Open(path, readOnly: false);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA journal_mode={mode};";
        var applied = Convert.ToString(
            await command.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
        Assert.Equal(mode, applied, ignoreCase: true);
    }

    private static async Task<(int WriteVersion, int ReadVersion)> ReadHeaderVersionsAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[100];
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
        var read = await stream.ReadAsync(buffer, cancellationToken);
        Assert.Equal(100, read);
        return (buffer[18], buffer[19]);
    }

    private static async Task<FileSnapshot> SnapshotAsync(string path, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        return new FileSnapshot(
            info.Length,
            info.CreationTimeUtc,
            info.LastWriteTimeUtc,
            await Sha256Async(path, cancellationToken));
    }

    private static async Task<string> Sha256Async(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static void AssertSnapshotsEqual(FileSnapshot expected, FileSnapshot actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.CreationUtc, actual.CreationUtc);
        Assert.Equal(expected.LastWriteUtc, actual.LastWriteUtc);
        Assert.Equal(expected.Sha256, actual.Sha256);
    }

    private static string[] Sidecars(string path) =>
        new[] { "-wal", "-shm", "-journal" }
            .Select(suffix => path + suffix)
            .Where(File.Exists)
            .ToArray();

    private static string NewCopy(string verifiedBackupPath, string runDirectory, string label)
    {
        var directory = Path.Combine(runDirectory, label);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "state.db");
        File.Copy(verifiedBackupPath, path, overwrite: false);
        return path;
    }

    private static string NextFreePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var directory = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        for (var suffix = 1; ; suffix++)
        {
            var candidate = Path.Combine(directory, $"{stem}-{suffix}.db");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
    }

    private static void AssertStringLongMapsEqual(
        IReadOnlyDictionary<string, long> expected,
        IReadOnlyDictionary<string, long> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, value) in expected)
        {
            Assert.True(actual.TryGetValue(key, out var actualValue), $"missing key {key}");
            Assert.Equal(value, actualValue);
        }
    }

    private static void AssertStringIntMapsEqual(
        IReadOnlyDictionary<string, int> expected,
        IReadOnlyDictionary<string, int> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach (var (key, value) in expected)
        {
            Assert.True(actual.TryGetValue(key, out var actualValue), $"missing key {key}");
            Assert.Equal(value, actualValue);
        }
    }

    private static async Task WriteBaselineAsync(
        string acceptanceRoot,
        string runId,
        string sourcePath,
        FileSnapshot source,
        (int WriteVersion, int ReadVersion) header,
        Inventory inventory,
        DatabaseBaseline baseline,
        CancellationToken cancellationToken)
    {
        var artifact = new
        {
            artifact = "rio-phase3-v1-baseline-v1",
            capturedUtc = DateTimeOffset.UtcNow,
            source = new
            {
                path = sourcePath,
                length = source.Length,
                creationUtc = source.CreationUtc,
                lastWriteUtc = source.LastWriteUtc,
                sha256 = source.Sha256,
                headerWriteVersion = header.WriteVersion,
                headerReadVersion = header.ReadVersion
            },
            inventory = new
            {
                userVersion = inventory.UserVersion,
                journalMode = inventory.JournalMode,
                integrity = inventory.Integrity,
                foreignKeyViolations = inventory.ForeignKeyViolations,
                tableCounts = inventory.TableCounts,
                taskStates = inventory.TaskStates,
                stepStatuses = inventory.StepStatuses,
                checkpointCount = inventory.CheckpointCount,
                checkpointsParseable = inventory.CheckpointsParseable,
                auditEventCount = inventory.AuditEventCount,
                schemaMigrationsTableCount = inventory.SchemaMigrationsTableCount,
                keyHashes = baseline.KeyHashes
            }
        };

        var path = Path.Combine(acceptanceRoot, $"baseline-{runId}.json");
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(artifact, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);
    }

    private static async Task WriteSummaryAsync(
        string acceptanceRoot,
        string runId,
        AcceptanceSummary summary,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(acceptanceRoot, $"acceptance-results-{runId}.json");
        await File.WriteAllTextAsync(
            path,
            JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);
    }

    private static string FindRuntimeAssembly()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var runtimeDll = Path.Combine(root, "src", "Rio.Runtime", "bin", configuration, "net10.0", "Rio.Runtime.dll");
        Assert.True(File.Exists(runtimeDll), $"Runtime assembly was not built at {runtimeDll}.");
        return runtimeDll;
    }

    private static Process StartHost(
        string runtimeDll,
        string databasePath,
        Uri endpoint,
        string backupDirectory)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(runtimeDll);
        start.Environment["RIO_DATABASE_PATH"] = databasePath;
        start.Environment["Backup__Directory"] = backupDirectory;
        start.Environment["Migration__AutoApply"] = "false";
        start.Environment["Ollama__Enabled"] = "true";
        start.Environment["Ollama__Endpoint"] = endpoint.ToString();
        start.Environment["Ollama__ModelReference"] = "qwen3.5:4b";
        start.Environment["Ollama__MaxContextTokens"] = "512";
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start RIO test process.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunHostToExitAsync(
        string runtimeDll,
        string databasePath,
        string backupDirectory,
        TimeSpan timeout)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(runtimeDll);
        start.Environment["RIO_DATABASE_PATH"] = databasePath;
        start.Environment["Backup__Directory"] = backupDirectory;
        start.Environment["Migration__AutoApply"] = "false";
        start.Environment["Ollama__Enabled"] = "false";
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start RIO test process.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(timeout);
        return (process.ExitCode, await stdout, await stderr);
    }

    private static async Task WaitForHealthAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
        Exception? lastError = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                var response = await SendAsync(Protocol.Health, new { });
                if (response.Status == "ok")
                {
                    Assert.Equal("ready", response.Result?.GetProperty("storage").GetString());
                    return;
                }
            }
            catch (IOException exception)
            {
                lastError = exception;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException("RIO host did not become healthy.", lastError);
    }

    private static async Task<string> WaitForTaskStateAsync(string taskId, string expected)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        string? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await SendAsync(Protocol.GetTask, new GetTaskRequest(taskId));
            last = response.Result?.GetProperty("taskState").GetString();
            if (last == expected)
            {
                return last;
            }

            await Task.Delay(100);
        }

        return last ?? "unknown";
    }

    private static async Task<string> WaitForTerminalAsync(string taskId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        string? last = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var response = await SendAsync(Protocol.GetTask, new GetTaskRequest(taskId));
            last = response.Result?.GetProperty("taskState").GetString();
            if (last is "canceled" or "failed" or "succeeded" or "interrupted" or "needs_review")
            {
                return last;
            }

            await Task.Delay(100);
        }

        return last ?? "unknown";
    }

    private static Task<IpcResponseEnvelope> SendAsync<T>(string operation, T payload)
    {
        var request = new IpcRequestEnvelope(
            Protocol.Version,
            Guid.NewGuid().ToString("N"),
            operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options),
            DateTimeOffset.UtcNow.AddSeconds(5));
        return new NamedPipeClient().SendAsync(request, CancellationToken.None);
    }

    private static async Task KillHostAsync(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed record AcceptanceCheck(string Name, string Status, string Detail);

    private sealed record AcceptanceSummary(
        DateTimeOffset GeneratedUtc,
        string SourcePath,
        string AcceptanceRoot,
        string RunDirectory,
        FileSnapshot? SourceBefore,
        FileSnapshot? SourceAfter,
        Inventory? SourceInventoryBefore,
        Inventory? SourceInventoryAfter,
        string? VerifiedBackupPath,
        string? VerifiedBackupSha256,
        long VerifiedBackupSizeBytes,
        IReadOnlyList<string> SidecarsBefore,
        IReadOnlyList<string> SidecarsAfter,
        IReadOnlyList<string> SidecarSizes,
        IReadOnlyList<AcceptanceCheck> Checks);

    private sealed record FileSnapshot(
        long Length,
        DateTime CreationUtc,
        DateTime LastWriteUtc,
        string Sha256);

    private sealed record MigrationRow(
        string MigrationId,
        int FromVersion,
        int ToVersion,
        string Checksum);

    private sealed record Inventory(
        int UserVersion,
        string JournalMode,
        string Integrity,
        long ForeignKeyViolations,
        IReadOnlyDictionary<string, long> TableCounts,
        IReadOnlyDictionary<string, int> TaskStates,
        IReadOnlyDictionary<string, int> StepStatuses,
        long CheckpointCount,
        bool CheckpointsParseable,
        long AuditEventCount,
        long SchemaMigrationsTableCount,
        long SchemaMigrationRows,
        IReadOnlyDictionary<string, long> Phase4TableCounts,
        IReadOnlyDictionary<string, long> OrphanCounts,
        IReadOnlyDictionary<string, string> KeyHashes);

    private static class AcceptanceNames
    {
        public static readonly string[] All =
        [
            "source_preflight",
            "verified_online_backup",
            "normal_v1_to_v2_migration",
            "data_and_identifier_preservation",
            "task_states_and_child_relationships",
            "checkpoint_and_audit_preservation",
            "foreign_key_integrity",
            "schema_and_migration_audit",
            "repeated_invocation_idempotency",
            "interruption_before_migration",
            "interruption_after_backup",
            "interruption_during_tasks_rebuild",
            "interruption_before_version_update",
            "interruption_after_version_update",
            "rollback_restore_and_retry",
            "restore_from_verified_backup",
            "stopped_host_file_copy_fallback",
            "v1_ipc_compatibility",
            "journal_mode_preservation",
            "backup_verification_and_no_overwrite",
            "source_preservation"
        ];

        public static readonly string[] MigrationChecks =
        [
            "normal_v1_to_v2_migration",
            "interruption_before_migration",
            "interruption_after_backup",
            "interruption_during_tasks_rebuild",
            "interruption_before_version_update",
            "interruption_after_version_update",
            "rollback_restore_and_retry",
            "restore_from_verified_backup",
            "stopped_host_file_copy_fallback",
            "v1_ipc_compatibility",
            "journal_mode_preservation",
            "backup_verification_and_no_overwrite"
        ];

        public static readonly string[] NormalChecks =
        [
            "data_and_identifier_preservation",
            "task_states_and_child_relationships",
            "checkpoint_and_audit_preservation",
            "foreign_key_integrity",
            "schema_and_migration_audit",
            "repeated_invocation_idempotency"
        ];
    }

    private sealed class BlockingOllama : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentBag<TcpClient> _clients = [];
        private Task? _acceptLoop;

        public Uri Endpoint { get; private set; } = null!;
        public TaskCompletionSource GenerationStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StartAsync()
        {
            _listener.Start();
            var endpoint = (IPEndPoint)_listener.LocalEndpoint;
            Endpoint = new Uri($"http://127.0.0.1:{endpoint.Port}/");
            _acceptLoop = AcceptLoopAsync(_stop.Token);
            return Task.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            foreach (var client in _clients)
            {
                client.Dispose();
            }

            if (_acceptLoop is not null)
            {
                try
                {
                    await _acceptLoop.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
                catch (SocketException)
                {
                }
            }

            _stop.Dispose();
        }

        private async Task AcceptLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                _clients.Add(client);
                _ = HandleClientAsync(client, cancellationToken);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            await using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1_024, leaveOpen: true))
            {
                var requestLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (requestLine is null)
                {
                    return;
                }

                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)))
                {
                }

                if (requestLine.StartsWith("GET /api/tags ", StringComparison.Ordinal))
                {
                    var body = Encoding.UTF8.GetBytes("{\"models\":[]}");
                    var header = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
                    return;
                }

                if (requestLine.StartsWith("POST /api/generate ", StringComparison.Ordinal))
                {
                    GenerationStarted.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}

public sealed class RealDatabaseAcceptanceFactAttribute : FactAttribute
{
    public RealDatabaseAcceptanceFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RIO_ACCEPTANCE_SOURCE")) ||
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("RIO_ACCEPTANCE_DIR")))
        {
            Skip =
                "Opt-in §11.8 acceptance. Set RIO_ACCEPTANCE_SOURCE and RIO_ACCEPTANCE_DIR to run on " +
                "a verified copy of a real Phase 3 database.";
        }
    }
}
