namespace Rio.Core;

/// <summary>
/// Supplies the current UTC time. Production code uses <see cref="SystemClock"/>; tests inject a
/// deterministic clock so migration timestamps and backup names are reproducible.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static SystemClock Instance { get; } = new();

    private SystemClock()
    {
    }

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

/// <summary>Deterministic clock for tests. It returns the configured instant on every call.</summary>
public sealed class FixedClock(DateTimeOffset utcNow) : IClock
{
    public DateTimeOffset UtcNow { get; } = utcNow;
}

/// <summary>
/// Generates opaque identifiers for durable records. Production code uses <see cref="GuidIdGenerator"/>;
/// tests inject <see cref="IncrementingIdGenerator"/> when a stable sequence is required.
/// </summary>
public interface IIdGenerator
{
    string NewId();
}

public sealed class GuidIdGenerator : IIdGenerator
{
    public static GuidIdGenerator Instance { get; } = new();

    private GuidIdGenerator()
    {
    }

    public string NewId() => Guid.NewGuid().ToString("N");
}

/// <summary>Deterministic identifier source for tests and fixtures.</summary>
public sealed class IncrementingIdGenerator(string prefix = "id") : IIdGenerator
{
    private long _next;

    public string NewId()
    {
        var value = Interlocked.Increment(ref _next);
        return $"{prefix}-{value:D6}";
    }
}
