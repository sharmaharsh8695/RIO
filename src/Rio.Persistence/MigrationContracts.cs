using Rio.Core;

namespace Rio.Persistence;

public sealed record MigrationInfo(
    string MigrationId,
    int FromVersion,
    int ToVersion,
    string Checksum);

public sealed record MigrationOptions
{
    /// <summary>Must be explicitly enabled before a v1 database may be upgraded in place.</summary>
    public bool AutoApply { get; init; }

    public string? BackupDirectory { get; init; }

    public IClock Clock { get; init; } = SystemClock.Instance;

    /// <summary>Test seam; production callers must leave this null so FTS5 is detected.</summary>
    internal bool? Fts5AvailableOverride { get; init; }

    /// <summary>Test seam for interruption injection at each migration stage.</summary>
    internal MigrationInterruptionHook? InterruptionHook { get; init; }
}

public sealed record MigrationResult(
    bool WasMigrated,
    int FromVersion,
    int ToVersion,
    string? BackupPath,
    TimeSpan Duration,
    IReadOnlyDictionary<string, long>? TableCounts = null);

public interface IMigrationRunner
{
    Task<int> GetCurrentVersionAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<MigrationInfo>> GetPendingMigrationsAsync(CancellationToken cancellationToken);

    Task<MigrationResult> MigrateAsync(MigrationOptions options, CancellationToken cancellationToken);
}

public enum MigrationStage
{
    BeforeBackup,
    AfterBackup,
    DuringTasksRebuild,
    BeforeVersionWrite,
    AfterVersionWrite
}

internal delegate Task MigrationInterruptionHook(MigrationStage stage, CancellationToken cancellationToken);
