namespace Rio.Experience;

/// <summary>
/// Application-owned experience port. Every operation requires an explicit existing scope; there
/// is no global or wildcard query. Experience content is untrusted data and never authorizes a
/// capability or action. The caller (not the model) supplies creation input.
/// </summary>
public interface IExperienceStore
{
    /// <summary>
    /// Creates the experience for the draft's task ID, or returns the existing record for that
    /// task ID. Retries may carry a different attempt ID and still return the original record.
    /// Creation writes the experience, supplied decisions/follow-ups/links and the deterministic
    /// <c>experience.created:&lt;task_id&gt;</c> audit event in one transaction. A task ID that
    /// belonged to a deleted experience is rejected with <see cref="ExperienceDeletedException"/>.
    /// </summary>
    Task<TaskExperience> RecordAsync(
        ExperienceDraft draft,
        CancellationToken cancellationToken);

    /// <summary>
    /// Loads the experience with the requested task ID within the explicit scope. The task ID is
    /// the logical identity of the experience.
    /// </summary>
    Task<TaskExperience?> FindByTaskAsync(
        string taskId,
        string scopeId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Loads one experience within the explicit scope, including its decisions, follow-ups,
    /// entity links and artifact links.
    /// </summary>
    Task<TaskExperience?> GetAsync(
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Finds independently stored experiences with the same objective hash in the explicit scope.
    /// The hash is a non-unique retrieval and deduplication-suggestion key only; results are
    /// bounded candidate advice and are never merged or overwritten.
    /// </summary>
    Task<IReadOnlyList<TaskExperience>> FindSimilarAsync(
        string objectiveHash,
        string scopeId,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Adds a meaningful product/task decision to an existing in-scope experience.</summary>
    Task<ExperienceDecision> AddDecisionAsync(
        string experienceId,
        string scopeId,
        DecisionDraft draft,
        CancellationToken cancellationToken);

    /// <summary>Adds an explicitly supplied follow-up owned by an existing in-scope experience.</summary>
    Task<FollowUp> AddFollowUpAsync(
        string experienceId,
        string scopeId,
        FollowUpDraft draft,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns a deterministic, bounded, paginated history query for one scope. Filters apply
    /// before pagination; continuation tokens are store-issued.
    /// </summary>
    Task<ExperiencePage> SearchAsync(
        ExperienceQuery query,
        CancellationToken cancellationToken);

    /// <summary>
    /// Same deterministic search semantics as <see cref="SearchAsync"/>, but the caller selects
    /// how many of the bounded candidate rows fit in its response. The continuation token offset
    /// always matches the number of items actually returned.
    /// </summary>
    Task<ExperiencePage> SearchBoundedAsync(
        ExperienceQuery query,
        PageItemSelector<ExperienceHit> selectCount,
        CancellationToken cancellationToken);

    /// <summary>Loads one in-scope non-deleted experience without loading child rows.</summary>
    Task<TaskExperience?> GetBaseAsync(
        string experienceId,
        string scopeId,
        CancellationToken cancellationToken);

    /// <summary>Loads one deterministic child page of an in-scope non-deleted experience.</summary>
    Task<ExperienceDecisionPage> GetDecisionPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceDecision> selectCount,
        CancellationToken cancellationToken);

    Task<ExperienceFollowUpPage> GetFollowUpPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<FollowUp> selectCount,
        CancellationToken cancellationToken);

    Task<ExperienceEntityLinkPage> GetEntityLinkPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceEntityLink> selectCount,
        CancellationToken cancellationToken);

    Task<ExperienceArtifactLinkPage> GetArtifactLinkPageAsync(
        string experienceId,
        string scopeId,
        int limit,
        string? continuationToken,
        PageItemSelector<ExperienceArtifactLink> selectCount,
        CancellationToken cancellationToken);

    /// <summary>Lists bounded filtered follow-ups in one scope with an optional exact experience filter.</summary>
    Task<FollowUpPage> ListFollowUpsAsync(
        FollowUpQuery query,
        PageItemSelector<FollowUp> selectCount,
        CancellationToken cancellationToken);

    /// <summary>
    /// Applies an owner summary correction inside one immediate transaction, changing only the
    /// three summaries and derived content hash and writing content-free idempotent audit.
    /// </summary>
    Task<ExperienceCorrectionResult> CorrectAsync(
        string experienceId,
        string scopeId,
        string operationId,
        string expectedContentHash,
        string reasonCode,
        string? executionSummary,
        string? outcomeSummary,
        string? decisionSummary,
        CancellationToken cancellationToken);

    /// <summary>
    /// Applies an explicit follow-up edit/transition inside one immediate transaction using the
    /// computed version token for optimistic concurrency and content-free idempotent audit.
    /// </summary>
    Task<FollowUp> UpdateFollowUpAsync(
        string scopeId,
        string followUpId,
        string operationId,
        string expectedVersion,
        string reasonCode,
        string text,
        DateTimeOffset? dueUtc,
        string priority,
        FollowUpState state,
        CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one experience within the explicit scope. The operation ID is idempotent: the same
    /// operation ID with the same parameters returns the existing result, and a reused operation ID
    /// with different parameters is rejected with <see cref="ExperienceOperationIdConflictException"/>
    /// after a content-free conflict audit is recorded. Experience-owned decisions, follow-ups and
    /// link rows are removed; the task identity is retained as a content-scrubbed deleted record so
    /// it cannot be silently recreated. Artifacts and memory rows remain, and derived memory is
    /// marked for review by the store implementation.
    /// </summary>
    Task<ExperienceDeletionResult> DeleteAsync(
        string experienceId,
        string scopeId,
        string operationId,
        string reasonCode,
        CancellationToken cancellationToken);
}
