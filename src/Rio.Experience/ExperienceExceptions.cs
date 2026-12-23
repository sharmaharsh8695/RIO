namespace Rio.Experience;

/// <summary>Input failed experience policy validation. Messages never contain experience content.</summary>
public sealed class ExperienceValidationException(string message) : Exception(message);

/// <summary>The experience does not exist in the requested scope, or the scope is unknown.</summary>
public sealed class ExperienceNotFoundException(string message) : Exception(message);

/// <summary>A deletion operation ID was reused with different parameters.</summary>
public sealed class ExperienceOperationIdConflictException(string message) : Exception(message);

/// <summary>Stale version/hash, unsupported status or disallowed state transition.</summary>
public sealed class ExperienceConflictException(string message) : Exception(message);

/// <summary>Input appears to contain credential-like content. Messages never echo the input.</summary>
public sealed class ExperienceCredentialLikeException(string message) : Exception(message);

/// <summary>
/// The serialized response, or a single item within it, cannot fit the protocol result ceiling.
/// No content is truncated; the runtime maps this to sanitized <c>result_too_large</c>.
/// </summary>
public sealed class ExperienceResultTooLargeException(string message) : Exception(message);

/// <summary>
/// A task experience with the requested task ID was previously deleted. Creation is rejected so
/// a deleted task identity cannot be silently recreated. Messages never contain experience content.
/// </summary>
public sealed class ExperienceDeletedException(string message) : Exception(message);
