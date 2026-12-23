namespace Rio.Memory;

/// <summary>
/// Application-owned memory port. Every operation requires an explicit scope; there is no global or
/// wildcard query. The model never calls this interface and can never authorize a write.
/// </summary>
public interface IMemoryStore
{
    Task<MemoryScope> EnsureScopeAsync(
        MemoryScopeKind kind,
        string scopeId,
        string? name,
        string? parentScopeId,
        CancellationToken cancellationToken);

    Task<MemoryScope?> GetScopeAsync(string scopeId, CancellationToken cancellationToken);

    Task<MemoryItem> AddAsync(MemoryDraft draft, CancellationToken cancellationToken);

    Task<MemoryItem> UpdateAsync(
        string memoryId,
        string scopeId,
        string expectedVersion,
        MemoryEdit edit,
        CancellationToken cancellationToken);

    Task<MemoryEvidence> AddEvidenceAsync(
        string memoryId,
        string scopeId,
        MemoryEvidenceDraft draft,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemoryEvidence>> GetEvidenceAsync(
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<MemoryLink>> GetLinksAsync(
        string memoryId,
        string scopeId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Promotes a candidate using an already-recorded independent evidence row. Rejects the item
    /// itself, model-only evidence and non-independent evidence.
    /// </summary>
    Task<MemoryItem> PromoteAsync(
        string memoryId,
        string scopeId,
        EpistemicClass newClass,
        string independentEvidenceRef,
        CancellationToken cancellationToken);

    /// <summary>
    /// Owner confirmation through trusted IPC. Atomically records user evidence and promotes the
    /// item; the model cannot call this path.
    /// </summary>
    Task<MemoryItem> ConfirmAsync(
        string memoryId,
        string scopeId,
        EpistemicClass newClass,
        string evidenceRef,
        CancellationToken cancellationToken);

    Task<MemoryItem?> GetAsync(string memoryId, string scopeId, CancellationToken cancellationToken);

    Task<MemoryPage> ListAsync(MemoryQuery query, CancellationToken cancellationToken);

    Task<IReadOnlyList<MemoryConflict>> FindConflictsAsync(
        string scopeId,
        CancellationToken cancellationToken);

    Task<MemoryEntity> EnsureEntityAsync(
        string scopeId,
        string canonicalName,
        string entityKind,
        IReadOnlyList<string>? aliases,
        CancellationToken cancellationToken);

    Task<MemoryDeletionResult> DeleteAsync(
        string memoryId,
        string scopeId,
        string operationId,
        MemoryDeletionMode mode,
        string reasonCode,
        CancellationToken cancellationToken);

    Task<MemoryExportResult> ExportAsync(
        MemoryExportRequest request,
        CancellationToken cancellationToken);
}
