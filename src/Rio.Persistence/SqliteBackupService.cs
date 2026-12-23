using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Rio.Persistence;

public sealed record BackupResult(string BackupPath, long SizeBytes, string Sha256);

public sealed record BackupVerification(bool IsValid, IReadOnlyList<string> FailedChecks);

public interface IBackupService
{
    /// <summary>
    /// Creates a transactionally consistent snapshot using SQLite's online backup API. The
    /// destination must not already exist; backups are never overwritten.
    /// </summary>
    Task<BackupResult> CreateConsistentBackupAsync(
        string sourceDatabasePath,
        string destinationPath,
        CancellationToken cancellationToken);

    /// <summary>
    /// Reopens the backup read-write and verifies integrity, version, row counts, task states,
    /// checkpoint JSON, foreign keys and key-column hashes against a baseline.
    /// </summary>
    Task<BackupVerification> VerifyBackupAsync(
        string backupPath,
        DatabaseBaseline baseline,
        CancellationToken cancellationToken);
}

public sealed class SqliteBackupService : IBackupService
{
    public static string BuildBackupFileName(int sourceVersion, DateTimeOffset utcNow) =>
        $"state-v{sourceVersion}-{utcNow.UtcDateTime.ToString("yyyyMMddTHHmmssfffZ", CultureInfo.InvariantCulture)}.db";

    public async Task<BackupResult> CreateConsistentBackupAsync(
        string sourceDatabasePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("RIO persistence is configured for Windows.");
        }

        var sourcePath = Path.GetFullPath(sourceDatabasePath);
        var backupPath = Path.GetFullPath(destinationPath);
        if (string.Equals(sourcePath, backupPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Backup destination must differ from the source database.");
        }

        var directory = Path.GetDirectoryName(backupPath)
            ?? throw new InvalidOperationException("Backup path must have a parent directory.");
        Directory.CreateDirectory(directory);
        PerUserAclVerifier.VerifyDirectory(directory);

        // Reserve a unique sibling path atomically. SQLite backs up into that exclusively created
        // file, and only a complete, hashed backup is moved to the requested destination. A failed
        // or partial file therefore never occupies a valid backup name, and the final move refuses
        // to replace a pre-existing destination.
        var partialPath = $"{backupPath}.partial-{Guid.NewGuid():N}";
        FileStream reservation;
        try
        {
            reservation = new FileStream(
                partialPath,
                FileMode.CreateNew,
                FileAccess.ReadWrite,
                FileShare.ReadWrite,
                bufferSize: 4096,
                FileOptions.None);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException(
                "Backup destination could not be reserved; no existing file was overwritten.", exception);
        }

        var sourceBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = sourcePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            ForeignKeys = false
        };
        var destinationBuilder = new SqliteConnectionStringBuilder
        {
            DataSource = partialPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = false
        };

        long length;
        string hash;
        try
        {
            await using (reservation)
            {
                try
                {
                    await using (var source = new SqliteConnection(sourceBuilder.ToString()))
                    await using (var destination = new SqliteConnection(destinationBuilder.ToString()))
                    {
                        await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                        await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
                        source.BackupDatabase(destination);
                        await FinalizeRollbackJournalAsync(destination, cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (SqliteException exception)
                {
                    throw new DatabaseUnavailableException(
                        "The online backup could not be created from the source database.", exception);
                }
            }

            // The exclusive reservation is released before hashing so the read handle never shares
            // the file with our own write handle. The partial name is unique and can never match the
            // documented backup pattern.
            PerUserAclVerifier.VerifyFile(partialPath);
            length = new FileInfo(partialPath).Length;
            await using (var stream = File.OpenRead(partialPath))
            {
                hash = Convert.ToHexStringLower(
                    await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
            }

            try
            {
                File.Move(partialPath, backupPath, overwrite: false);
            }
            catch (IOException exception)
            {
                throw new InvalidOperationException(
                    "Backup destination already exists; backups are never overwritten.", exception);
            }
        }
        catch
        {
            DeletePartialArtifacts(partialPath);
            throw;
        }

        return new BackupResult(backupPath, length, hash);
    }

    private static async Task FinalizeRollbackJournalAsync(
        SqliteConnection destination,
        CancellationToken cancellationToken)
    {
        await using var command = destination.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=DELETE;";
        var mode = Convert.ToString(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (!string.Equals(mode, "delete", StringComparison.OrdinalIgnoreCase))
        {
            throw new DatabaseUnavailableException(
                "The backup destination could not be finalized as a self-contained database.");
        }
    }

    private static void DeletePartialArtifacts(string partialPath)
    {
        // Cleanup is best effort. These names contain ".partial-" and therefore can never match
        // the documented backup filename, so a leftover file cannot be mistaken for a valid backup.
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm", "-journal" })
        {
            try
            {
                File.Delete(partialPath + suffix);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public async Task<BackupVerification> VerifyBackupAsync(
        string backupPath,
        DatabaseBaseline baseline,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("RIO persistence is configured for Windows.");
        }

        var path = Path.GetFullPath(backupPath);
        if (!File.Exists(path))
        {
            return new BackupVerification(false, ["missing"]);
        }

        PerUserAclVerifier.VerifyFile(path);
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 2
        };

        try
        {
            await using var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var failures = await DatabaseVerifier.VerifyAsync(
                connection, null, baseline, baseline.UserVersion, cancellationToken).ConfigureAwait(false);
            return new BackupVerification(failures.Count == 0, failures);
        }
        catch (SqliteException)
        {
            return new BackupVerification(false, ["open"]);
        }
    }
}
