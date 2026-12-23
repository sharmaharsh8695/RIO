using Rio.Core;

namespace Rio.Persistence;

/// <summary>
/// Construction options for <see cref="SqliteDatabase"/>. Migration policy is supplied by the
/// runtime composition root so the persistence layer never reads process-global configuration.
/// </summary>
public sealed record SqliteDatabaseOptions
{
    public required string DatabasePath { get; init; }

    /// <summary>
    /// When false (the default), a database older than the current schema is not modified; startup
    /// fails closed with <see cref="MigrationRequiredException"/>.
    /// </summary>
    public bool AutoApplyMigrations { get; init; }

    /// <summary>Directory for verified pre-migration backups. Null selects the per-user default.</summary>
    public string? BackupDirectory { get; init; }

    public IClock Clock { get; init; } = SystemClock.Instance;
}

public static class AppDataBackupPath
{
    public static string GetDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("The per-user Local Application Data directory is unavailable.");
        }

        return Path.Combine(localAppData, "RIO", "backups");
    }
}
