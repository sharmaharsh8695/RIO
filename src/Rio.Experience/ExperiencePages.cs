namespace Rio.Experience;

/// <summary>
/// Chooses how many of the supplied candidate rows fit in the caller's bounded response. The
/// store supplies a factory for the exact continuation token that would accompany a returned count,
/// so the caller can measure the actual serialized response before choosing a prefix.
/// </summary>
public delegate int PageItemSelector<T>(
    IReadOnlyList<T> candidates,
    Func<int, string?> continuationTokenForCount);

/// <summary>Deterministic, bounded, scope-bound follow-up query.</summary>
public sealed record FollowUpQuery
{
    public required string ScopeId { get; init; }

    public string? ExperienceId { get; init; }

    public FollowUpState? State { get; init; }

    public FollowUpSourceKind? SourceKind { get; init; }

    public int Limit { get; init; } = ExperiencePolicy.DefaultListLimit;

    public string? ContinuationToken { get; init; }
}

public sealed record FollowUpPage(
    IReadOnlyList<FollowUp> Items,
    string? ContinuationToken);

public sealed record ExperienceDecisionPage(
    IReadOnlyList<ExperienceDecision> Items,
    string? ContinuationToken);

public sealed record ExperienceFollowUpPage(
    IReadOnlyList<FollowUp> Items,
    string? ContinuationToken);

public sealed record ExperienceEntityLinkPage(
    IReadOnlyList<ExperienceEntityLink> Items,
    string? ContinuationToken);

public sealed record ExperienceArtifactLinkPage(
    IReadOnlyList<ExperienceArtifactLink> Items,
    string? ContinuationToken);

public sealed record ExperienceCorrectionResult(
    string ExperienceId,
    string TaskId,
    string ScopeId,
    string ContentHash,
    IReadOnlyList<string> ChangedFields);
