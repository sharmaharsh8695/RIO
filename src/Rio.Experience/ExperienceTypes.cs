namespace Rio.Experience;

/// <summary>
/// Terminal outcome recorded for a task experience. The values are the closed set defined by
/// section 7.1 of the Phase 4 specification. <see cref="Partial"/> is an experience outcome and
/// does not add a task state.
/// </summary>
public enum ExperienceOutcome
{
    Succeeded,
    Failed,
    Canceled,
    Interrupted,
    Partial
}

/// <summary>Durable lifecycle status of an experience record.</summary>
public enum ExperienceStatus
{
    Active,
    Archived,
    Redacted,
    Deleted
}

public enum ExperienceSensitivity
{
    Normal,
    Personal,
    Sensitive
}

/// <summary>
/// Experience metadata is long-term until user deletion. The persisted schema value is
/// <c>long</c>; the specification describes the same class as long-term retention.
/// </summary>
public enum ExperienceRetentionClass
{
    Long
}

public enum ExperienceSourceTrust
{
    TrustedUser,
    System,
    ModelInferred
}

public enum ExperienceArtifactRole
{
    Produced,
    Referenced,
    Modified
}

public enum FollowUpSourceKind
{
    Experience,
    Event,
    Obligation,
    User
}

public enum FollowUpState
{
    Open,
    Suggested,
    Accepted,
    Dismissed,
    Completed,
    Expired
}

/// <summary>
/// Durable task experience. The scalar members mirror <c>TaskExperiences</c> in schema v2.
/// Related rows are included only by read operations that explicitly load them; their presence
/// never changes task identity or the one-experience-per-task rule.
/// </summary>
public sealed record TaskExperience
{
    public required string ExperienceId { get; init; }

    /// <summary>Unique logical identity of the experience.</summary>
    public required string TaskId { get; init; }

    public string? SessionId { get; init; }

    public required string ScopeId { get; init; }

    public required string Objective { get; init; }

    /// <summary>Non-unique retrieval and deduplication-suggestion key.</summary>
    public required string ObjectiveHash { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public DateTimeOffset? StartedUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }

    public required ExperienceOutcome Outcome { get; init; }

    public string? ExecutionSummary { get; init; }

    public string? OutcomeSummary { get; init; }

    public string? DecisionSummary { get; init; }

    public required int Importance { get; init; }

    public required ExperienceSensitivity Sensitivity { get; init; }

    public required ExperienceRetentionClass RetentionClass { get; init; }

    public required ExperienceStatus Status { get; init; }

    public required ExperienceSourceTrust SourceTrust { get; init; }

    public required string PolicyVersion { get; init; }

    public DateTimeOffset? LastVerifiedUtc { get; init; }

    public required string ContentHash { get; init; }

    public required bool DerivedStale { get; init; }

    public IReadOnlyList<ExperienceDecision> Decisions { get; init; } = [];

    public IReadOnlyList<FollowUp> FollowUps { get; init; } = [];

    public IReadOnlyList<ExperienceEntityLink> Entities { get; init; } = [];

    public IReadOnlyList<ExperienceArtifactLink> Artifacts { get; init; } = [];
}

/// <summary>
/// Application-owned creation input. Identity, record ID, created time, status, content hash and
/// audit rows are assigned by the store; callers cannot supply or override them.
/// </summary>
public sealed record ExperienceDraft
{
    public required string TaskId { get; init; }

    public string? SessionId { get; init; }

    /// <summary>
    /// Existing project or user scope. The caller must resolve and supply this explicitly; there is
    /// no default scope and this draft never creates one.
    /// </summary>
    public required string ScopeId { get; init; }

    public required string Objective { get; init; }

    /// <summary>
    /// Optional caller-supplied SHA-256 objective hash. When omitted, the persistence stage derives
    /// it from the exact objective text using <see cref="ExperiencePolicy.Hash"/>.
    /// </summary>
    public string? ObjectiveHash { get; init; }

    public DateTimeOffset? StartedUtc { get; init; }

    public DateTimeOffset? CompletedUtc { get; init; }

    public required ExperienceOutcome Outcome { get; init; }

    public string? ExecutionSummary { get; init; }

    public string? OutcomeSummary { get; init; }

    public string? DecisionSummary { get; init; }

    public required int Importance { get; init; }

    public ExperienceSensitivity Sensitivity { get; init; } = ExperienceSensitivity.Normal;

    public ExperienceRetentionClass RetentionClass { get; init; } = ExperienceRetentionClass.Long;

    public ExperienceSourceTrust SourceTrust { get; init; } = ExperienceSourceTrust.System;

    public string PolicyVersion { get; init; } = ExperiencePolicy.CurrentPolicyVersion;

    public DateTimeOffset? LastVerifiedUtc { get; init; }

    public bool DerivedStale { get; init; }

    /// <summary>
    /// Stable identifier for this creation attempt. It is used only for diagnostic audit events and
    /// is never the identity of the experience.
    /// </summary>
    public required string AttemptId { get; init; }

    /// <summary>Initial experience-owned decisions written in the same creation transaction.</summary>
    public IReadOnlyList<DecisionDraft>? Decisions { get; init; }

    /// <summary>Initial experience-owned follow-ups written in the same creation transaction.</summary>
    public IReadOnlyList<FollowUpDraft>? FollowUps { get; init; }

    /// <summary>Existing same-scope entities associated with the experience at creation.</summary>
    public IReadOnlyList<string>? EntityIds { get; init; }

    /// <summary>Existing artifacts associated with the experience at creation.</summary>
    public IReadOnlyList<ExperienceArtifactLinkDraft>? Artifacts { get; init; }
}

public sealed record ExperienceDecision
{
    public required string DecisionId { get; init; }

    public required string ExperienceId { get; init; }

    public required string Summary { get; init; }

    public string? Rationale { get; init; }

    public required DateTimeOffset DecidedUtc { get; init; }
}

/// <summary>Only meaningful product/task decisions belong here, never low-level step logs.</summary>
public sealed record DecisionDraft
{
    public required string Summary { get; init; }

    public string? Rationale { get; init; }
}

public sealed record FollowUp
{
    public required string FollowUpId { get; init; }

    /// <summary>Experience-owned follow-up; null for proactive follow-ups.</summary>
    public string? ExperienceId { get; init; }

    public required FollowUpSourceKind SourceKind { get; init; }

    public string? SourceRef { get; init; }

    public required string ScopeId { get; init; }

    public required string Text { get; init; }

    public DateTimeOffset? DueUtc { get; init; }

    /// <summary>
    /// Bounded opaque priority value. The specification defines no closed priority vocabulary, so
    /// this contract deliberately does not invent one.
    /// </summary>
    public required string Priority { get; init; }

    public required FollowUpState State { get; init; }

    public required DateTimeOffset CreatedUtc { get; init; }

    public required DateTimeOffset UpdatedUtc { get; init; }

    public string? DecidedBy { get; init; }
}

/// <summary>
/// Explicitly supplied follow-up input. Creation time, update time and experience ownership are
/// assigned by the store; pending task steps are never converted into follow-ups automatically.
/// </summary>
public sealed record FollowUpDraft
{
    public required FollowUpSourceKind SourceKind { get; init; }

    public string? SourceRef { get; init; }

    public required string ScopeId { get; init; }

    public required string Text { get; init; }

    public DateTimeOffset? DueUtc { get; init; }

    public required string Priority { get; init; }

    public FollowUpState State { get; init; } = FollowUpState.Open;

    public string? DecidedBy { get; init; }
}

/// <summary>Existing same-scope entity association. The join row itself has no scope column.</summary>
public sealed record ExperienceEntityLink
{
    public required string ExperienceId { get; init; }

    public required string EntityId { get; init; }
}

/// <summary>
/// Existing artifact association. Linking never creates an artifact and never copies artifact
/// metadata into the experience.
/// </summary>
public sealed record ExperienceArtifactLink
{
    public required string ExperienceId { get; init; }

    public required string ArtifactId { get; init; }

    public required ExperienceArtifactRole Role { get; init; }
}

/// <summary>Artifact association supplied before the experience identity is assigned.</summary>
public sealed record ExperienceArtifactLinkDraft
{
    public required string ArtifactId { get; init; }

    public required ExperienceArtifactRole Role { get; init; }
}

/// <summary>
/// Deterministic, scope-bound history query. Date, entity and outcome filters are the filters
/// required by the approved IPC operation; results are always paginated.
/// </summary>
public sealed record ExperienceQuery
{
    public required string ScopeId { get; init; }

    public ExperienceOutcome? Outcome { get; init; }

    public string? EntityId { get; init; }

    public DateTimeOffset? CreatedFromUtc { get; init; }

    public DateTimeOffset? CreatedToUtc { get; init; }

    public int Limit { get; init; } = ExperiencePolicy.DefaultListLimit;

    public string? ContinuationToken { get; init; }
}

public sealed record ExperiencePage(
    IReadOnlyList<ExperienceHit> Items,
    string? ContinuationToken);

/// <summary>Bounded list projection; it deliberately omits full summaries and related rows.</summary>
public sealed record ExperienceHit(
    string ExperienceId,
    string TaskId,
    string? SessionId,
    string ScopeId,
    string Objective,
    string ObjectiveHash,
    ExperienceOutcome Outcome,
    ExperienceStatus Status,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? CompletedUtc,
    int Importance,
    ExperienceSensitivity Sensitivity,
    string ContentHash);

public sealed record ExperienceDeletionResult(
    string ExperienceId,
    string ScopeId,
    string TaskId,
    ExperienceOutcome Outcome,
    string TombstoneId,
    bool AlreadyDeleted);
