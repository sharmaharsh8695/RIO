namespace Rio.Persistence;

/// <summary>
/// The database schema is older than the runtime supports and automatic migration is disabled.
/// The message is safe to show to a local caller: it contains versions only, never data.
/// </summary>
public sealed class MigrationRequiredException(int currentVersion, int supportedVersion)
    : InvalidOperationException(
        $"Database schema version {currentVersion} requires migration to version {supportedVersion}; automatic migration is disabled.")
{
    public int CurrentVersion { get; } = currentVersion;
    public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>The database was written by a newer runtime and must not be modified by this one.</summary>
public sealed class UnsupportedDatabaseVersionException(int foundVersion, int supportedVersion)
    : InvalidOperationException(
        $"Database schema version {foundVersion} is newer than the supported version {supportedVersion}; the database was not modified.")
{
    public int FoundVersion { get; } = foundVersion;
    public int SupportedVersion { get; } = supportedVersion;
}

/// <summary>An unversioned, non-empty SQLite database is never migrated or overwritten silently.</summary>
public sealed class UnversionedDatabaseException()
    : InvalidOperationException(
        "An unversioned SQLite database already contains objects; refusing to overwrite or migrate it.");

/// <summary>The database could not be opened or is not a valid SQLite database.</summary>
public sealed class DatabaseUnavailableException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);

/// <summary>
/// A migration or migration verification failed. The transaction was rolled back, any verified
/// pre-migration backup is retained, and the runtime must refuse to start.
/// </summary>
public sealed class DatabaseMigrationFailedException(string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException);
