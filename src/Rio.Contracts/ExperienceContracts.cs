using System.Text.Json.Serialization;

namespace Rio.Contracts;

// IPC v2 experience/follow-up DTOs. Field names and enum-like wire values are exact parts of the
// Stage 4 contract. Requests never accept actor, role, ownership or authorization fields.

public sealed record ExperienceListRequest(
    string ScopeId,
    string? Outcome = null,
    string? EntityId = null,
    DateTimeOffset? CreatedFromUtc = null,
    DateTimeOffset? CreatedToUtc = null,
    int? Limit = null,
    string? ContinuationToken = null);

public sealed record ExperienceSummary(
    string ExperienceId,
    string TaskId,
    string? SessionId,
    string ScopeId,
    string Objective,
    string ObjectiveHash,
    string Outcome,
    string Status,
    string CreatedUtc,
    string? CompletedUtc,
    int Importance,
    string Sensitivity,
    string ContentHash);

public sealed record ExperienceListResult(
    IReadOnlyList<ExperienceSummary> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record ExperienceGetRequest(
    string ScopeId,
    string ExperienceId,
    string Section,
    int? Limit = null,
    string? ContinuationToken = null);

public sealed record ExperienceDecisionView(
    string DecisionId,
    string ExperienceId,
    string Summary,
    string? Rationale,
    string DecidedUtc);

public sealed record ExperienceEntityLinkView(
    string ExperienceId,
    string EntityId);

public sealed record ExperienceArtifactLinkView(
    string ExperienceId,
    string ArtifactId,
    string Role);

public sealed record ExperienceOverviewResult(
    string ExperienceId,
    string TaskId,
    string? SessionId,
    string ScopeId,
    string Outcome,
    string Status,
    string CreatedUtc,
    string? StartedUtc,
    string? CompletedUtc,
    string? LastVerifiedUtc,
    string ContentHash,
    bool DerivedStale);

public sealed record ExperienceObjectiveResult(
    string ExperienceId,
    string ScopeId,
    string TaskId,
    string Objective,
    string ObjectiveHash,
    string ContentHash);

public sealed record ExperienceSummariesResult(
    string ExperienceId,
    string ScopeId,
    string? ExecutionSummary,
    string? OutcomeSummary,
    string? DecisionSummary,
    string ContentHash);

public sealed record ExperienceDecisionsResult(
    string ExperienceId,
    IReadOnlyList<ExperienceDecisionView> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record ExperienceFollowUpsResult(
    string ExperienceId,
    IReadOnlyList<FollowUpView> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record ExperienceEntitiesResult(
    string ExperienceId,
    IReadOnlyList<ExperienceEntityLinkView> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record ExperienceArtifactsResult(
    string ExperienceId,
    IReadOnlyList<ExperienceArtifactLinkView> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record ExperienceDeleteRequest(
    string ScopeId,
    string ExperienceId,
    string OperationId,
    string ReasonCode);

public sealed record ExperienceDeleteIpcResult(
    string ExperienceId,
    string ScopeId,
    string TaskId,
    string Outcome,
    string TombstoneId,
    bool AlreadyDeleted);

public sealed record FollowUpListRequest(
    string ScopeId,
    string? ExperienceId = null,
    string? State = null,
    string? SourceKind = null,
    int? Limit = null,
    string? ContinuationToken = null);

public sealed record FollowUpView(
    string FollowUpId,
    string? ExperienceId,
    string SourceKind,
    string? SourceRef,
    string ScopeId,
    string Text,
    string? DueUtc,
    string Priority,
    string State,
    string CreatedUtc,
    string UpdatedUtc,
    string? DecidedBy,
    string Version);

public sealed record FollowUpListResult(
    IReadOnlyList<FollowUpView> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ContinuationToken);

public sealed record FollowUpUpdateRequest(
    string ScopeId,
    string FollowUpId,
    string OperationId,
    string ExpectedVersion,
    string ReasonCode,
    string Text,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? DueUtc,
    string Priority,
    string State);

public sealed record ExperienceCorrectRequest(
    string ScopeId,
    string ExperienceId,
    string OperationId,
    string ExpectedContentHash,
    string ReasonCode,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ExecutionSummary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? OutcomeSummary,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? DecisionSummary);

public sealed record ExperienceCorrectResult(
    string ExperienceId,
    string TaskId,
    string ScopeId,
    string ContentHash,
    IReadOnlyList<string> ChangedFields);
