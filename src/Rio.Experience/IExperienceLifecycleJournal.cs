namespace Rio.Experience;

/// <summary>
/// Durable, content-free lifecycle markers for terminal task experience creation. A marker is
/// written before a task reaches its terminal state so a crash between the terminal transition and
/// the experience transaction can be reconciled at the next safe startup. Markers never contain
/// objectives, summaries, error payloads or credentials.
/// </summary>
public interface IExperienceLifecycleJournal
{
    /// <summary>
    /// Records that the task is expected to produce an experience. The marker is idempotent per
    /// task ID; repeated calls with different attempt IDs keep the original marker.
    /// </summary>
    Task MarkCreationPendingAsync(
        string taskId,
        string attemptId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks every currently nonterminal task as expecting an experience before startup recovery
    /// classifies prior work as interrupted. Existing markers are preserved.
    /// </summary>
    Task MarkNonTerminalTasksPendingAsync(
        string attemptId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>
    /// Returns terminal task IDs that have a pending marker but no experience row. Deleted
    /// experiences keep their scrubbed row and are therefore not returned for recreation.
    /// </summary>
    Task<IReadOnlyList<string>> ListUnresolvedTaskIdsAsync(
        int limit,
        CancellationToken cancellationToken);
}
