using System.Text.RegularExpressions;

namespace Rio.Capabilities.Sandbox;

/// <summary>
/// In-memory, scoped workspace used by the Phase 3 sandbox capability pack. It is not a
/// production filesystem adapter: every path is confined to <c>/sandbox</c>, and nothing
/// outside this object is read or written.
/// </summary>
public sealed class SandboxWorkspace
{
    public const string Root = "/sandbox";
    private static readonly Regex PathPattern = new(
        "^/sandbox(?:/(?!\\.{1,2}(?:/|$))[A-Za-z0-9._-]+)*/?$",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(100));

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

    public SandboxWorkspace()
    {
        _files[$"{Root}/notes.txt"] = "Sandbox seed note.";
    }

    public static bool TryNormalize(string? path, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || path.Length > 256 || path.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        if (!PathPattern.IsMatch(path))
        {
            return false;
        }

        foreach (var segment in path.Split('/'))
        {
            if (segment is "." or "..")
            {
                return false;
            }
        }

        normalized = path.Length > Root.Length ? path.TrimEnd('/') : Root;
        return true;
    }

    public bool Exists(string path)
    {
        if (!TryNormalize(path, out var normalized))
        {
            return false;
        }

        lock (_gate)
        {
            return _files.ContainsKey(normalized);
        }
    }

    public bool TryRead(string path, out string content)
    {
        content = string.Empty;
        if (!TryNormalize(path, out var normalized))
        {
            return false;
        }

        lock (_gate)
        {
            return _files.TryGetValue(normalized, out content!);
        }
    }

    public bool Write(string path, string content)
    {
        if (!TryNormalize(path, out var normalized) || normalized == Root)
        {
            return false;
        }

        lock (_gate)
        {
            _files[normalized] = content;
        }

        return true;
    }

    public bool Delete(string path)
    {
        if (!TryNormalize(path, out var normalized) || normalized == Root)
        {
            return false;
        }

        lock (_gate)
        {
            return _files.Remove(normalized);
        }
    }

    public IReadOnlyList<string> List(string path)
    {
        if (!TryNormalize(path, out var normalized))
        {
            return [];
        }

        var prefix = normalized == Root ? Root + "/" : normalized + "/";
        lock (_gate)
        {
            return _files.Keys
                .Where(file => file.StartsWith(prefix, StringComparison.Ordinal))
                .OrderBy(file => file, StringComparer.Ordinal)
                .ToList();
        }
    }
}
