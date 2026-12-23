using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Rio.Persistence;

/// <summary>
/// Forward-only migration runner. It owns schema version detection, the verified pre-migration
/// online backup, transaction handling and post-migration verification. Runtime policy (whether
/// automatic migration is allowed) is passed in through <see cref="MigrationOptions"/>.
/// </summary>
public sealed class SqliteMigrationRunner : IMigrationRunner
{
    public const int CurrentVersion = SchemaV2.Version;

    public static IReadOnlyList<MigrationInfo> Migrations { get; } =
    [
        new(SchemaV2.MigrationId, 1, SchemaV2.Version, SchemaV2.Checksum)
    ];

    private readonly SqliteDatabaseOptions _options;
    private readonly IBackupService _backupService;

    public SqliteMigrationRunner(SqliteDatabaseOptions options, IBackupService? backupService = null)
    {
        _options = options;
        _backupService = backupService ?? new SqliteBackupService();
    }

    public async Task<int> GetCurrentVersionAsync(CancellationToken cancellationToken)
    {
        var path = Path.GetFullPath(_options.DatabasePath);
        if (!File.Exists(path))
        {
            return 0;
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            ForeignKeys = false,
            DefaultTimeout = 2
        };
        try
        {
            await using var connection = new SqliteConnection(builder.ToString());
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return await ReadUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new DatabaseUnavailableException(
                "The database could not be opened or is not a valid SQLite database.", exception);
        }
    }

    public async Task<IReadOnlyList<MigrationInfo>> GetPendingMigrationsAsync(CancellationToken cancellationToken)
    {
        var version = await GetCurrentVersionAsync(cancellationToken).ConfigureAwait(false);
        if (version > CurrentVersion)
        {
            throw new UnsupportedDatabaseVersionException(version, CurrentVersion);
        }

        return Migrations
            .Where(migration => migration.FromVersion >= version && migration.ToVersion > version)
            .ToArray();
    }

    public Task<MigrationResult> MigrateAsync(MigrationOptions options, CancellationToken cancellationToken) =>
        MigrateCoreAsync(options, options.InterruptionHook, cancellationToken);

    private async Task<MigrationResult> MigrateCoreAsync(
        MigrationOptions options,
        MigrationInterruptionHook? interruptionHook,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var path = Path.GetFullPath(_options.DatabasePath);
        var directory = Path.GetDirectoryName(path)
            ?? throw new InvalidOperationException("Database path must have a parent directory.");
        Directory.CreateDirectory(directory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            ForeignKeys = false,
            DefaultTimeout = 2
        };

        await using var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new DatabaseUnavailableException(
                "The database could not be opened or is not a valid SQLite database.", exception);
        }

        try
        {
            await ExecuteAsync(connection, null, "PRAGMA busy_timeout=2000;", cancellationToken).ConfigureAwait(false);
            var version = await ReadUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
            if (version > CurrentVersion)
            {
                throw new UnsupportedDatabaseVersionException(version, CurrentVersion);
            }

            var objectCount = await CountUserObjectsAsync(connection, null, cancellationToken).ConfigureAwait(false);
            if (version == 0 && objectCount != 0)
            {
                throw new UnversionedDatabaseException();
            }

            if (version == 0)
            {
                await CreateFreshDatabaseAsync(connection, options, cancellationToken).ConfigureAwait(false);
                return new MigrationResult(true, 0, CurrentVersion, null, stopwatch.Elapsed);
            }

            if (version == CurrentVersion)
            {
                return new MigrationResult(false, version, version, null, stopwatch.Elapsed);
            }

            if (!options.AutoApply)
            {
                throw new MigrationRequiredException(version, CurrentVersion);
            }

            return await ApplyPendingMigrationsAsync(
                connection, path, version, options, interruptionHook, stopwatch, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new DatabaseUnavailableException(
                "The database could not be opened or is not a valid SQLite database.", exception);
        }
    }

    private async Task<MigrationResult> ApplyPendingMigrationsAsync(
        SqliteConnection connection,
        string databasePath,
        int fromVersion,
        MigrationOptions options,
        MigrationInterruptionHook? interruptionHook,
        Stopwatch stopwatch,
        CancellationToken cancellationToken)
    {
        var baseline = await DatabaseInventory.CaptureAsync(connection, null, fromVersion, cancellationToken)
            .ConfigureAwait(false);

        if (interruptionHook is not null)
        {
            try
            {
                await interruptionHook(MigrationStage.BeforeBackup, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new DatabaseMigrationFailedException(
                    "Migration was interrupted before the backup step; the database was not modified.", exception);
            }
        }

        var backupDirectory = string.IsNullOrWhiteSpace(options.BackupDirectory)
            ? AppDataBackupPath.GetDefault()
            : Path.GetFullPath(options.BackupDirectory);
        Directory.CreateDirectory(backupDirectory);
        var backupPath = NextBackupPath(backupDirectory, fromVersion, options.Clock.UtcNow);
        BackupResult backup;
        try
        {
            backup = await _backupService
                .CreateConsistentBackupAsync(databasePath, backupPath, cancellationToken)
                .ConfigureAwait(false);
            var backupVerification = await _backupService
                .VerifyBackupAsync(backup.BackupPath, baseline, cancellationToken)
                .ConfigureAwait(false);
            if (!backupVerification.IsValid)
            {
                throw new DatabaseMigrationFailedException(
                    $"The pre-migration backup failed verification ({string.Join(",", backupVerification.FailedChecks)}); migration was not started.");
            }
        }
        catch (DatabaseMigrationFailedException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DatabaseMigrationFailedException(
                "The pre-migration backup could not be created or verified; migration was not started.",
                exception);
        }

        if (interruptionHook is not null)
        {
            try
            {
                await interruptionHook(MigrationStage.AfterBackup, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new DatabaseMigrationFailedException(
                    "Migration was interrupted after the verified backup; the database was not modified.", exception);
            }
        }

        var ftsAvailable = options.Fts5AvailableOverride ??
            await SchemaV2.IsFts5AvailableAsync(connection, cancellationToken).ConfigureAwait(false);

        try
        {
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=OFF;", cancellationToken).ConfigureAwait(false);
            await using var transaction = connection.BeginTransaction();
            await SchemaV2.ApplyV1ToV2Async(
                connection, transaction, ftsAvailable, interruptionHook, cancellationToken).ConfigureAwait(false);

            if (interruptionHook is not null)
            {
                await interruptionHook(MigrationStage.BeforeVersionWrite, cancellationToken).ConfigureAwait(false);
            }

            await ExecuteAsync(
                connection, transaction, $"PRAGMA user_version={CurrentVersion};", cancellationToken)
                .ConfigureAwait(false);
            await SchemaV2.RecordMigrationAsync(
                connection, transaction, fromVersion, backup.BackupPath, options.Clock, cancellationToken)
                .ConfigureAwait(false);

            if (interruptionHook is not null)
            {
                await interruptionHook(MigrationStage.AfterVersionWrite, cancellationToken).ConfigureAwait(false);
            }

            var failures = await DatabaseVerifier.VerifyAsync(
                connection, transaction, baseline, CurrentVersion, cancellationToken).ConfigureAwait(false);
            if (failures.Count != 0)
            {
                throw new DatabaseMigrationFailedException(
                    $"Migration verification failed ({string.Join(",", failures)}); the transaction was rolled back.");
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DatabaseMigrationFailedException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DatabaseMigrationFailedException(
                "Database migration failed safely; the transaction was rolled back and the verified backup was retained.",
                exception);
        }
        finally
        {
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=ON;", CancellationToken.None)
                .ConfigureAwait(false);
        }

        var postMigrationFailures = await DatabaseVerifier.VerifyAsync(
            connection, null, baseline, CurrentVersion, cancellationToken).ConfigureAwait(false);
        if (postMigrationFailures.Count != 0)
        {
            throw new DatabaseMigrationFailedException(
                $"Post-migration verification failed ({string.Join(",", postMigrationFailures)}); the verified backup was retained.");
        }

        return new MigrationResult(
            true, fromVersion, CurrentVersion, backup.BackupPath, stopwatch.Elapsed, baseline.TableCounts);
    }

    private static string NextBackupPath(string backupDirectory, int sourceVersion, DateTimeOffset utcNow)
    {
        var fileName = SqliteBackupService.BuildBackupFileName(sourceVersion, utcNow);
        var path = Path.Combine(backupDirectory, fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        for (var suffix = 1; File.Exists(path); suffix++)
        {
            path = Path.Combine(backupDirectory, $"{stem}-{suffix}.db");
        }

        return path;
    }

    private static async Task CreateFreshDatabaseAsync(
        SqliteConnection connection,
        MigrationOptions options,
        CancellationToken cancellationToken)
    {
        // A brand-new empty database intentionally starts in WAL mode, matching the pre-M0 Phase 1
        // runtime behavior. Existing v1/v2 databases are never switched; their journal mode is
        // preserved across startup, migration, rollback and interruption.
        await EnableWalAsync(connection, cancellationToken).ConfigureAwait(false);
        var ftsAvailable = options.Fts5AvailableOverride ??
            await SchemaV2.IsFts5AvailableAsync(connection, cancellationToken).ConfigureAwait(false);

        try
        {
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=OFF;", cancellationToken).ConfigureAwait(false);
            await using (var transaction = connection.BeginTransaction())
            {
                await SchemaV1.CreateAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
                await SchemaV2.ApplyV1ToV2Async(
                    connection, transaction, ftsAvailable, null, cancellationToken).ConfigureAwait(false);
                await ExecuteAsync(
                    connection, transaction, $"PRAGMA user_version={CurrentVersion};", cancellationToken)
                    .ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new DatabaseMigrationFailedException(
                "The empty database could not be initialized at the current schema version.", exception);
        }
        finally
        {
            await ExecuteAsync(connection, null, "PRAGMA foreign_keys=ON;", CancellationToken.None)
                .ConfigureAwait(false);
        }

        var failures = await VerifyFreshDatabaseAsync(connection, cancellationToken).ConfigureAwait(false);
        if (failures.Count != 0)
        {
            throw new DatabaseMigrationFailedException(
                $"Fresh database verification failed ({string.Join(",", failures)}).");
        }
    }

    private static async Task<IReadOnlyList<string>> VerifyFreshDatabaseAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>();
        var integrity = Convert.ToString(
            await ScalarAsync(connection, null, "PRAGMA integrity_check;", cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (!string.Equals(integrity, "ok", StringComparison.Ordinal))
        {
            failures.Add("integrity");
        }

        var version = await ReadUserVersionAsync(connection, null, cancellationToken).ConfigureAwait(false);
        if (version != CurrentVersion)
        {
            failures.Add("user_version");
        }

        foreach (var table in SchemaV2.Phase4Tables)
        {
            if (!await ObjectExistsAsync(connection, "table", table, cancellationToken).ConfigureAwait(false))
            {
                failures.Add($"missing:{table}");
            }
        }

        if (!await ObjectExistsAsync(connection, "table", "SearchIndex", cancellationToken).ConfigureAwait(false) &&
            !await ObjectExistsAsync(connection, "table", "SearchTerms", cancellationToken).ConfigureAwait(false))
        {
            failures.Add("missing:search");
        }

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            failures.Add("foreign_keys");
        }

        return failures;
    }

    private static async Task<bool> ObjectExistsAsync(
        SqliteConnection connection,
        string type,
        string name,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type=$type AND name=$name;";
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$name", name);
        return Convert.ToInt64(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture) != 0;
    }

    private static async Task EnableWalAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReadUserVersionAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(connection, transaction, "PRAGMA user_version;", cancellationToken)
            .ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task<long> CountUserObjectsAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        var value = await ScalarAsync(
            connection,
            transaction,
            "SELECT COUNT(*) FROM sqlite_master WHERE name NOT LIKE 'sqlite_%';",
            cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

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

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
