namespace Rio.Core;

public enum TaskState
{
    Queued,
    Running,
    AwaitingApproval,
    CancelRequested,
    Succeeded,
    Failed,
    Canceled,
    Interrupted,
    NeedsReview
}

public static class TaskStateMachine
{
    private static readonly IReadOnlyDictionary<TaskState, HashSet<TaskState>> Allowed =
        new Dictionary<TaskState, HashSet<TaskState>>
        {
            [TaskState.Queued] = [TaskState.Running, TaskState.CancelRequested, TaskState.Interrupted],
            [TaskState.Running] = [TaskState.AwaitingApproval, TaskState.CancelRequested, TaskState.Succeeded, TaskState.Failed, TaskState.Canceled, TaskState.Interrupted],
            [TaskState.AwaitingApproval] = [TaskState.Queued, TaskState.Failed, TaskState.Canceled, TaskState.Interrupted],
            [TaskState.CancelRequested] = [TaskState.Canceled, TaskState.Failed, TaskState.Interrupted],
            [TaskState.Interrupted] = [TaskState.Queued, TaskState.NeedsReview],
            [TaskState.NeedsReview] = []
        };

    public static bool IsTerminal(TaskState state) =>
        state is TaskState.Succeeded or TaskState.Failed or TaskState.Canceled or TaskState.NeedsReview;

    public static bool CanTransition(TaskState from, TaskState to) =>
        Allowed.TryGetValue(from, out var transitions) && transitions.Contains(to);

    public static void EnsureTransition(TaskState from, TaskState to)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidTaskTransitionException(from, to);
        }
    }
}

public sealed class InvalidTaskTransitionException(TaskState from, TaskState to)
    : InvalidOperationException($"Task transition from '{from}' to '{to}' is not allowed.")
{
    public TaskState From { get; } = from;
    public TaskState To { get; } = to;
}
