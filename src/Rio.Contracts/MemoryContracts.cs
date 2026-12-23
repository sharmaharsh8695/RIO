namespace Rio.Contracts;

// IPC v2 memory DTOs. Enum-like values are explicit snake_case strings so the wire contract is
// independent of CLR enum names and numeric serialization. List results never carry content.

public sealed record MemoryListRequest(
    string ScopeId,
    string? Category = null,
    string? Status = null,
    string? EpistemicClass = null,
    string? Sensitivity = null,
    DateTimeOffset? CreatedFromUtc = null,
    DateTimeOffset? CreatedToUtc = null,
    int? Limit = null,
    string? ContinuationToken = null);

public sealed record MemorySummary(
    string MemoryId,
    string ScopeId,
    string Category,
    string? Subject,
    string? Predicate,
    int Importance,
    int Confidence,
    string Sensitivity,
    string EpistemicClass,
    string Status,
    string SourceState,
    string CreatedUtc,
    string UpdatedUtc,
    string RetentionClass,
    string? ExpiresUtc,
    string ContentHash,
    string? SupersedesMemoryId);

public sealed record MemoryListResult(
    IReadOnlyList<MemorySummary> Items,
    string? ContinuationToken);

public sealed record MemoryGetRequest(string ScopeId, string MemoryId);

public sealed record MemoryEvidenceView(
    string EvidenceId,
    string SourceKind,
    string? SourceRef,
    string SourceTrust,
    string? AssertedUtc,
    string ObservedUtc,
    string FragmentHash,
    bool Independent);

public sealed record MemoryLinkView(
    string LinkId,
    string FromMemoryId,
    string ToMemoryId,
    string Kind,
    string CreatedUtc);

public sealed record MemoryGetResult(
    string MemoryId,
    string ScopeId,
    string Category,
    string? Subject,
    string? Predicate,
    System.Text.Json.JsonElement? ObjectJson,
    string Content,
    int Importance,
    int Confidence,
    string Sensitivity,
    string EpistemicClass,
    string Status,
    string SourceState,
    string? ValidFromUtc,
    string? ValidToUtc,
    string CreatedUtc,
    string UpdatedUtc,
    string RetentionClass,
    string? ExpiresUtc,
    string SourceKind,
    string? SourceRef,
    string SourceTrust,
    string? SourceHash,
    string ExtractionMethod,
    string? ModelRef,
    string ContentHash,
    string? SupersedesMemoryId,
    bool DerivedStale,
    IReadOnlyList<MemoryEvidenceView> Evidence,
    IReadOnlyList<MemoryLinkView> Links);

public sealed record MemoryUpdateRequest(
    string ScopeId,
    string MemoryId,
    string ExpectedVersion,
    string Content,
    string ReasonCode,
    string? Subject = null,
    string? Predicate = null,
    System.Text.Json.JsonElement? ObjectJson = null,
    int? Importance = null,
    int? Confidence = null,
    string? Sensitivity = null,
    string? RetentionClass = null,
    DateTimeOffset? ValidFromUtc = null,
    DateTimeOffset? ValidToUtc = null,
    string? EpistemicClass = null);

public sealed record MemoryConfirmRequest(
    string ScopeId,
    string MemoryId,
    string NewClass,
    string EvidenceRef);

public sealed record MemoryDeleteRequest(
    string ScopeId,
    string MemoryId,
    string OperationId,
    string Mode,
    string ReasonCode);

public sealed record MemoryDeleteIpcResult(
    string MemoryId,
    string TombstoneId,
    string Mode,
    bool AlreadyDeleted);

public sealed record MemoryExportIpcRequest(
    string ScopeId,
    string DestinationName,
    string Format = "json",
    string? Category = null,
    string? Status = null,
    int? Limit = null);

public sealed record MemoryExportIpcResult(
    string FileName,
    int ItemCount,
    bool Truncated,
    DateTimeOffset CreatedUtc);
