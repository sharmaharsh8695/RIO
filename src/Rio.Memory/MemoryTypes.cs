using System.Text.Json;

namespace Rio.Memory;

/// <summary>
/// Durable-memory domain types for Phase 4 M1a. The record model mirrors §6.2 of
/// <c>docs/architecture/PHASE_4_SPECIFICATION.md</c> and the v2 <c>MemoryItems</c> table exactly.
/// Working memory is not represented here because it is not a durable row.
/// </summary>
public enum MemoryScopeKind
{
    User,
    Project,
    Task,
    Session
}

public enum MemoryCategory
{
    Semantic,
    Episodic,
    Project,
    Procedural
}

public enum MemorySensitivity
{
    Normal,
    Personal,
    Sensitive
}

public enum EpistemicClass
{
    ConfirmedUserFact,
    UserIntention,
    UserPreference,
    VerifiedTaskOutcome,
    ExternalClaim,
    ModelInferredCandidate,
    UnknownConflicting
}

public enum MemoryStatus
{
    Candidate,
    Active,
    Superseded,
    Contradicted,
    Deleted,
    Expired
}

public enum MemorySourceState
{
    Active,
    SourceDeleted
}

public enum RetentionClass
{
    Ephemeral,
    Short,
    Standard,
    Long,
    Permanent
}

public enum MemorySourceKind
{
    UserExplicit,
    TaskOutcome,
    Conversation,
    ProjectFile,
    Event,
    Artifact
}

public enum MemorySourceTrust
{
    TrustedUser,
    System,
    UntrustedExternal,
    ModelInferred
}

public enum MemoryExtractionMethod
{
    Deterministic,
    ModelAssisted,
    UserCreated
}

public enum MemoryLinkKind
{
    Related,
    Supersedes,
    DerivedFrom,
    Contradicts
}

public enum MemoryConflictStatus
{
    Open,
    Resolved,
    Unresolvable
}

public enum MemoryDeletionMode
{
    Soft,
    Hard
}

public sealed record MemoryScope(
    string ScopeId,
    MemoryScopeKind Kind,
    string? Name,
    string? ParentScopeId,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Explicitly supplied memory input. M1a never creates a draft from a model or a conversation
/// automatically; the caller is responsible for supplying the epistemic class and provenance.
/// </summary>
public sealed record MemoryDraft
{
    public required string ScopeId { get; init; }

    public required MemoryCategory Category { get; init; }

    public string? Subject { get; init; }

    public string? Predicate { get; init; }

    public JsonElement? ObjectJson { get; init; }

    public required string Content { get; init; }

    public required int Importance { get; init; }

    public required int Confidence { get; init; }

    public MemorySensitivity Sensitivity { get; init; } = MemorySensitivity.Normal;

    public required EpistemicClass EpistemicClass { get; init; }

    public required MemorySourceKind SourceKind { get; init; }

    public string? SourceRef { get; init; }

    public required MemorySourceTrust SourceTrust { get; init; }

    public string? SourceHash { get; init; }

    public required MemoryExtractionMethod ExtractionMethod { get; init; }

    public string? ModelRef { get; init; }

    public required RetentionClass RetentionClass { get; init; }

    public DateTimeOffset? ValidFromUtc { get; init; }

    public DateTimeOffset? ValidToUtc { get; init; }

    public DateTimeOffset? ExpiresUtc { get; init; }

    public string PolicyVersion { get; init; } = MemoryPolicy.CurrentPolicyVersion;

    /// <summary>Existing entities in the same scope that this memory refers to.</summary>
    public IReadOnlyList<string>? EntityIds { get; init; }

    /// <summary>Additional independent evidence supplied with the initial record.</summary>
    public IReadOnlyList<MemoryEvidenceDraft>? Evidence { get; init; }
}

public sealed record MemoryItem
{
    public required string MemoryId { get; init; }

    public required string ScopeId { get; init; }

    public required MemoryCategory Category { get; init; }

    public string? Subject { get; init; }

    public string? Predicate { get; init; }

    public JsonElement? ObjectJson { get; init; }

    public required string Content { get; init; }

    public required int Importance { get; init; }

    public required int Confidence { get; init; }

    public required MemorySensitivity Sensitivity { get; init; }

    public required EpistemicClass EpistemicClass { get; init; }

    public required MemoryStatus Status { get; init; }

    public required MemorySourceState SourceState { get; init; }

    public DateTimeOffset? ValidFromUtc { get; init; }

    public DateTimeOffset? ValidToUtc { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required DateTimeOffset UpdatedUtc { get; init; }

    public DateTimeOffset? LastAccessedUtc { get; init; }

    public required int AccessCount { get; init; }

    public required RetentionClass RetentionClass { get; init; }

    public DateTimeOffset? ExpiresUtc { get; init; }

    public required MemorySourceKind SourceKind { get; init; }

    public string? SourceRef { get; init; }

    public required MemorySourceTrust SourceTrust { get; init; }

    public string? SourceHash { get; init; }

    public required MemoryExtractionMethod ExtractionMethod { get; init; }

    public string? ModelRef { get; init; }

    public required string PolicyVersion { get; init; }

    public required string ContentHash { get; init; }

    public string? SupersedesMemoryId { get; init; }

    public required bool DerivedStale { get; init; }

    /// <summary>
    /// Optimistic-concurrency token used by <see cref="IMemoryStore.UpdateAsync"/>. The immutable v2
    /// schema has no version column, so the content hash is the deterministic token: any correction
    /// changes the content and therefore the hash.
    /// </summary>
    public string Version => ContentHash;
}

public sealed record MemoryEvidenceDraft
{
    public required MemorySourceKind SourceKind { get; init; }

    public string? SourceRef { get; init; }

    public required MemorySourceTrust SourceTrust { get; init; }

    public DateTimeOffset? AssertedUtc { get; init; }

    public DateTimeOffset? ObservedUtc { get; init; }

    /// <summary>Hash of the evidence fragment. Never the fragment text itself.</summary>
    public string? FragmentHash { get; init; }

    public bool Independent { get; init; }
}

public sealed record MemoryEvidence(
    string EvidenceId,
    string MemoryId,
    MemorySourceKind SourceKind,
    string? SourceRef,
    MemorySourceTrust SourceTrust,
    DateTimeOffset? AssertedUtc,
    DateTimeOffset ObservedUtc,
    string FragmentHash,
    bool Independent);

/// <summary>
/// A user correction. Null optional members preserve the current value; an explicit value replaces
/// it. Updates never modify the previous row in place: they create a new version and mark the old
/// row <see cref="MemoryStatus.Superseded"/>.
/// </summary>
public sealed record MemoryEdit
{
    public required string Content { get; init; }

    public string? Subject { get; init; }

    public string? Predicate { get; init; }

    public JsonElement? ObjectJson { get; init; }

    public int? Importance { get; init; }

    public int? Confidence { get; init; }

    public MemorySensitivity? Sensitivity { get; init; }

    public RetentionClass? RetentionClass { get; init; }

    public DateTimeOffset? ValidFromUtc { get; init; }

    public DateTimeOffset? ValidToUtc { get; init; }

    public EpistemicClass? EpistemicClass { get; init; }

    public required string ReasonCode { get; init; }
}

public sealed record MemoryQuery
{
    public required string ScopeId { get; init; }

    public MemoryCategory? Category { get; init; }

    public MemoryStatus? Status { get; init; }

    public EpistemicClass? EpistemicClass { get; init; }

    public MemorySensitivity? Sensitivity { get; init; }

    public DateTimeOffset? CreatedFromUtc { get; init; }

    public DateTimeOffset? CreatedToUtc { get; init; }

    /// <summary>Optional deterministic substring filter. M1a does not rank results.</summary>
    public string? Text { get; init; }

    public int Limit { get; init; } = 50;

    public string? ContinuationToken { get; init; }
}

public sealed record MemoryPage(IReadOnlyList<MemoryItem> Items, string? ContinuationToken);

public sealed record MemoryLink(
    string LinkId,
    string FromMemoryId,
    string ToMemoryId,
    MemoryLinkKind Kind,
    DateTimeOffset CreatedUtc);

public sealed record MemoryConflict(
    string ConflictId,
    string? Subject,
    string? Predicate,
    string MemoryAId,
    string MemoryBId,
    MemoryConflictStatus Status,
    string? ResolvedBy,
    DateTimeOffset? ResolvedUtc);

public sealed record MemoryEntity(
    string EntityId,
    string ScopeId,
    string CanonicalName,
    string EntityKind,
    IReadOnlyList<string> Aliases);

public sealed record MemoryDeletionResult(
    string MemoryId,
    string ScopeId,
    string TombstoneId,
    MemoryDeletionMode Mode,
    bool AlreadyDeleted);

public sealed record MemoryExportRequest
{
    public required string ScopeId { get; init; }

    /// <summary>A file name inside the owner-approved export root. Never a full path.</summary>
    public required string DestinationName { get; init; }

    public MemoryCategory? Category { get; init; }

    public MemoryStatus? Status { get; init; }

    public int Limit { get; init; } = 200;
}

public sealed record MemoryExportResult(
    string FileName,
    int ItemCount,
    bool Truncated,
    DateTimeOffset CreatedUtc);

/// <summary>Runtime configuration for the opt-in M1a memory feature.</summary>
public sealed record MemoryOptions
{
    public bool Enabled { get; init; }

    public string? ExportRoot { get; init; }

    public int MaxExportItems { get; init; } = 500;
}
