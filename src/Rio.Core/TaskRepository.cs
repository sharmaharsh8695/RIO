using System.Text.Json;
using Rio.Contracts;

namespace Rio.Core;

public sealed record TaskDocument(
    string TaskId,
    string SessionId,
    string ClientSubmissionId,
    string InputText,
    TaskState State,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    JsonElement? Result,
    IpcError? Error,
    bool CancellationRequested,
    DateTimeOffset? StartedUtc = null);

public sealed record CreateSubmissionResult(TaskDocument Task, bool WasCreated);

public interface ITaskRepository
{
    Task<CreateSubmissionResult> CreateSubmissionAsync(
        string clientSubmissionId,
        string inputText,
        CancellationToken cancellationToken);

    Task<TaskDocument?> GetTaskAsync(string taskId, CancellationToken cancellationToken);
    Task<TaskDocument?> TryClaimNextQueuedAsync(CancellationToken cancellationToken);
    Task<TaskDocument?> RequestCancellationAsync(string taskId, CancellationToken cancellationToken);
    Task<TaskDocument> CompleteAsync(
        string taskId,
        TaskState terminalState,
        JsonElement? result,
        IpcError? error,
        CancellationToken cancellationToken);
    Task RecoverAfterUncleanShutdownAsync(CancellationToken cancellationToken);
}

public interface ITaskWakeup
{
    void Signal();
    ValueTask WaitAsync(CancellationToken cancellationToken);
}
