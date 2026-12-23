using Microsoft.Data.Sqlite;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.Versioning;

namespace Rio.Persistence;

public sealed class SqliteDatabase
{
    private readonly SqliteDatabaseOptions _options;

    public SqliteDatabase(string databasePath)
        : this(new SqliteDatabaseOptions { DatabasePath = databasePath })
    {
    }

    public SqliteDatabase(SqliteDatabaseOptions options)
    {
        _options = options;
        DatabasePath = Path.GetFullPath(options.DatabasePath);
    }

    public string DatabasePath { get; }

    /// <summary>
    /// Verifies the data path, then delegates all schema-version handling, backup and migration
    /// work to <see cref="SqliteMigrationRunner"/>. A database older than the current version is
    /// only modified when the caller explicitly enabled automatic migration.
    /// </summary>
    public async Task<MigrationResult> InitializeAsync(CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("RIO Phase 1 persistence is configured for Windows.");
        }

        var directory = Path.GetDirectoryName(DatabasePath)
            ?? throw new InvalidOperationException("Database path must have a parent directory.");
        Directory.CreateDirectory(directory);
        PerUserAclVerifier.VerifyDirectory(directory);
        if (File.Exists(DatabasePath))
        {
            PerUserAclVerifier.VerifyFile(DatabasePath);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
            Pooling = false,
            DefaultTimeout = 5
        };
        ConnectionString = builder.ToString();

        var runner = new SqliteMigrationRunner(_options);
        var result = await runner.MigrateAsync(new MigrationOptions
        {
            AutoApply = _options.AutoApplyMigrations,
            BackupDirectory = _options.BackupDirectory,
            Clock = _options.Clock
        }, cancellationToken).ConfigureAwait(false);

        PerUserAclVerifier.VerifyFile(DatabasePath);
        return result;
    }

    internal string ConnectionString { get; private set; } = string.Empty;
    internal SqliteConnection CreateConnection() => new(ConnectionString);
}

[SupportedOSPlatform("windows")]
public static class PerUserAclVerifier
{
    private const string WorldSid = "S-1-1-0";
    private const string AuthenticatedUsersSid = "S-1-5-11";
    private const string BuiltinUsersSid = "S-1-5-32-545";
    private const string BuiltinGuestsSid = "S-1-5-32-546";
    private const string InteractiveSid = "S-1-5-4";

    private const FileSystemRights WriteRights =
        FileSystemRights.Write |
        FileSystemRights.Modify |
        FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles |
        FileSystemRights.CreateFiles |
        FileSystemRights.CreateDirectories |
        FileSystemRights.AppendData |
        FileSystemRights.WriteData |
        FileSystemRights.WriteAttributes |
        FileSystemRights.WriteExtendedAttributes |
        FileSystemRights.ChangePermissions |
        FileSystemRights.TakeOwnership |
        FileSystemRights.FullControl;

    public static void VerifyDirectory(string path)
    {
        EnsureWindows();
        var security = new DirectoryInfo(path).GetAccessControl(
            AccessControlSections.Access | AccessControlSections.Owner);
        Verify(security, path);
    }

    public static void VerifyFile(string path)
    {
        EnsureWindows();
        var security = new FileInfo(path).GetAccessControl(
            AccessControlSections.Access | AccessControlSections.Owner);
        Verify(security, path);
    }

    private static void Verify(FileSystemSecurity security, string path)
    {
        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User
            ?? throw new UnauthorizedAccessException("Current Windows user identity is unavailable.");
        var rules = security.GetAccessRules(
                includeExplicit: true,
                includeInherited: true,
                targetType: typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToArray();
        var hasOwnerFullControl = rules.Any(rule =>
            rule.AccessControlType == AccessControlType.Allow &&
            rule.IdentityReference.Equals(currentUser) &&
            (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl);
        if (!hasOwnerFullControl)
        {
            throw new UnauthorizedAccessException(
                $"RIO data path does not grant the current user full control: {path}");
        }

        var broadSids = new HashSet<string>(StringComparer.Ordinal)
        {
            WorldSid, AuthenticatedUsersSid, BuiltinUsersSid, BuiltinGuestsSid, InteractiveSid
        };
        var broadWrite = rules.Any(rule =>
            rule.AccessControlType == AccessControlType.Allow &&
            rule.IdentityReference is SecurityIdentifier sid &&
            broadSids.Contains(sid.Value) &&
            (rule.FileSystemRights & WriteRights) != 0);
        if (broadWrite)
        {
            throw new UnauthorizedAccessException(
                $"RIO data path grants write access to a broad Windows principal: {path}");
        }
    }

    private static void EnsureWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("RIO data ACL verification requires Windows.");
        }
    }
}

public static class AppDataDatabasePath
{
    public static string GetDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("The per-user Local Application Data directory is unavailable.");
        }

        return Path.Combine(localAppData, "RIO", "state.db");
    }
}
