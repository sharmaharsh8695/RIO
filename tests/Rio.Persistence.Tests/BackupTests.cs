using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Core;
using Rio.Persistence;
using Xunit;

namespace Rio.Persistence.Tests;

public sealed class BackupTests
{
    [Fact]
    public async Task OnlineBackupCapturesCommittedSnapshotWhileAWriterHoldsTheLock()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupPath = Path.Combine(MigrationTestSupport.NewBackupDirectory(), "online-backup.db");
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await SeedCommittedHistoryAsync(database);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 2);

            await using var writer = MigrationTestSupport.Open(path);
            await writer.OpenAsync();
            await using (var transaction = writer.BeginTransaction())
            {
                await using var uncommitted = writer.CreateCommand();
                uncommitted.Transaction = transaction;
                uncommitted.CommandText = """
                    INSERT INTO AuditEvents(event_type, details_json, created_utc)
                    VALUES ('uncommitted.event','{}','2026-12-12T10:00:00.0000000+00:00');
                    """;
                await uncommitted.ExecuteNonQueryAsync();

                var service = new SqliteBackupService();
                var backup = await service.CreateConsistentBackupAsync(path, backupPath, CancellationToken.None);
                var verification = await service.VerifyBackupAsync(backup.BackupPath, baseline, CancellationToken.None);
                Assert.True(verification.IsValid, string.Join(",", verification.FailedChecks));

                await using var copy = MigrationTestSupport.Open(backupPath, mode: SqliteOpenMode.ReadOnly);
                await copy.OpenAsync();
                await using var count = copy.CreateCommand();
                count.CommandText = "SELECT COUNT(*) FROM AuditEvents;";
                Assert.Equal(baseline.TableCounts["AuditEvents"], Convert.ToInt64(await count.ExecuteScalarAsync()));
                Assert.Equal(2, await ReadVersionAsync(copy));

                await using var integrity = copy.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check;";
                Assert.Equal("ok", Convert.ToString(await integrity.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
            }
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(Path.GetDirectoryName(backupPath)!);
        }
    }

    [Fact]
    public async Task BackupRemainsValidWithoutAShmSidecar()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupPath = Path.Combine(MigrationTestSupport.NewBackupDirectory(), "shm-independent.db");
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await SeedCommittedHistoryAsync(database);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 2);

            var service = new SqliteBackupService();
            var backup = await service.CreateConsistentBackupAsync(path, backupPath, CancellationToken.None);

            var shmPath = backup.BackupPath + "-shm";
            if (File.Exists(shmPath))
            {
                File.Delete(shmPath);
            }

            Assert.False(File.Exists(shmPath));
            var verification = await service.VerifyBackupAsync(backup.BackupPath, baseline, CancellationToken.None);
            Assert.True(verification.IsValid, string.Join(",", verification.FailedChecks));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(Path.GetDirectoryName(backupPath)!);
        }
    }

    [Fact]
    public async Task BackupVerificationRejectsAChangedCopy()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupPath = Path.Combine(MigrationTestSupport.NewBackupDirectory(), "tampered.db");
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await SeedCommittedHistoryAsync(database);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 2);

            var service = new SqliteBackupService();
            var backup = await service.CreateConsistentBackupAsync(path, backupPath, CancellationToken.None);

            await using (var connection = MigrationTestSupport.Open(backup.BackupPath))
            {
                await connection.OpenAsync();
                await using var delete = connection.CreateCommand();
                delete.CommandText = "DELETE FROM AuditEvents WHERE event_id=(SELECT MIN(event_id) FROM AuditEvents);";
                await delete.ExecuteNonQueryAsync();
            }

            var verification = await service.VerifyBackupAsync(backup.BackupPath, baseline, CancellationToken.None);
            Assert.False(verification.IsValid);
            Assert.Contains("count:AuditEvents", verification.FailedChecks);
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(Path.GetDirectoryName(backupPath)!);
        }
    }

    [Fact]
    public async Task BackupDestinationIsNeverOverwrittenAndExistingBytesArePreserved()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupPath = Path.Combine(MigrationTestSupport.NewBackupDirectory(), "existing.db");
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var service = new SqliteBackupService();
            await service.CreateConsistentBackupAsync(path, backupPath, CancellationToken.None);
            var beforeHash = MigrationTestSupport.FileHash(backupPath);
            var beforeLength = new FileInfo(backupPath).Length;

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.CreateConsistentBackupAsync(path, backupPath, CancellationToken.None));

            Assert.Equal(beforeHash, MigrationTestSupport.FileHash(backupPath));
            Assert.Equal(beforeLength, new FileInfo(backupPath).Length);
            Assert.DoesNotContain(
                Directory.GetFiles(Path.GetDirectoryName(backupPath)!),
                file => Path.GetFileName(file).Contains(".partial-", StringComparison.Ordinal));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(Path.GetDirectoryName(backupPath)!);
        }
    }

    [Fact]
    public async Task ConcurrentBackupDestinationCreationAllowsExactlyOneWinner()
    {
        var path = MigrationTestSupport.NewDatabasePath();
        var backupPath = Path.Combine(MigrationTestSupport.NewBackupDirectory(), "race.db");
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            await SeedCommittedHistoryAsync(database);
            var baseline = await MigrationTestSupport.CaptureAsync(path, 2);
            var service = new SqliteBackupService();

            var outcomes = await Task.WhenAll(
                TryBackupAsync(service, path, backupPath),
                TryBackupAsync(service, path, backupPath));

            Assert.Single(outcomes, outcome => outcome.Result is not null);
            Assert.Single(outcomes, outcome => outcome.Error is not null);
            Assert.IsType<InvalidOperationException>(
                outcomes.Single(outcome => outcome.Error is not null).Error);

            var winner = outcomes.Single(outcome => outcome.Result is not null).Result!;
            Assert.Equal(backupPath, winner.BackupPath);
            var verification = await service.VerifyBackupAsync(
                winner.BackupPath, baseline, CancellationToken.None);
            Assert.True(verification.IsValid, string.Join(",", verification.FailedChecks));
            Assert.DoesNotContain(
                Directory.GetFiles(Path.GetDirectoryName(backupPath)!),
                file => Path.GetFileName(file).Contains(".partial-", StringComparison.Ordinal));
        }
        finally
        {
            MigrationTestSupport.DeleteDatabaseDirectory(path);
            MigrationTestSupport.DeleteDirectory(Path.GetDirectoryName(backupPath)!);
        }
    }

    [Fact]
    public async Task FailedOnlineBackupLeavesNoDestinationOrPartialArtifact()
    {
        var directory = MigrationTestSupport.NewBackupDirectory();
        var backupPath = Path.Combine(directory, "failed.db");
        try
        {
            var service = new SqliteBackupService();
            await Assert.ThrowsAsync<DatabaseUnavailableException>(
                () => service.CreateConsistentBackupAsync(
                    Path.Combine(directory, "missing-source.db"),
                    backupPath,
                    CancellationToken.None));

            Assert.False(File.Exists(backupPath));
            Assert.DoesNotContain(
                Directory.GetFiles(directory),
                file => Path.GetFileName(file).Contains(".partial-", StringComparison.Ordinal));
        }
        finally
        {
            MigrationTestSupport.DeleteDirectory(directory);
        }
    }

    [Fact]
    public void BackupFileNameCarriesSourceVersionAndUtcTimestamp()
    {
        var name = SqliteBackupService.BuildBackupFileName(
            1, new DateTimeOffset(2026, 12, 12, 10, 30, 0, 123, TimeSpan.Zero));
        Assert.Equal("state-v1-20261212T103000123Z.db", name);
    }

    private static async Task<(BackupResult? Result, Exception? Error)> TryBackupAsync(
        SqliteBackupService service,
        string sourcePath,
        string destinationPath)
    {
        try
        {
            return (await service.CreateConsistentBackupAsync(
                sourcePath, destinationPath, CancellationToken.None), null);
        }
        catch (Exception exception)
        {
            return (null, exception);
        }
    }

    private static async Task SeedCommittedHistoryAsync(SqliteDatabase database)
    {
        var repository = new SqliteTaskRepository(database);
        var created = await repository.CreateSubmissionAsync(
            Guid.NewGuid().ToString("N"), "backup fixture", CancellationToken.None);
        await repository.TryClaimNextQueuedAsync(CancellationToken.None);
        using var result = JsonDocument.Parse("""{"kind":"clarification","summary":"fixture"}""");
        await repository.CompleteAsync(
            created.Task.TaskId, TaskState.Succeeded, result.RootElement.Clone(), null, CancellationToken.None);
    }

    private static async Task<int> ReadVersionAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
    }
}
