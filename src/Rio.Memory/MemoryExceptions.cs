namespace Rio.Memory;

/// <summary>Input failed memory policy validation. Messages never contain memory content.</summary>
public sealed class MemoryValidationException(string message) : Exception(message);

/// <summary>The memory does not exist in the requested scope, or the scope itself is unknown.</summary>
public sealed class MemoryNotFoundException(string message) : Exception(message);

/// <summary>The caller supplied a stale optimistic-concurrency token.</summary>
public sealed class MemoryVersionConflictException(string message) : Exception(message);

/// <summary>A deletion operation ID was reused with different parameters.</summary>
public sealed class MemoryOperationIdConflictException(string message) : Exception(message);

/// <summary>A supersession or conflict rule refused the requested change.</summary>
public sealed class MemoryConflictException(string message) : Exception(message);

/// <summary>The requested export file already exists; exports never overwrite.</summary>
public sealed class MemoryExportExistsException(string message) : Exception(message);

/// <summary>The bounded export limit would be exceeded.</summary>
public sealed class MemoryExportTooLargeException(string message) : Exception(message);
