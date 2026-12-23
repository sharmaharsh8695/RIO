using Rio.Contracts;

namespace Rio.Agent;

public enum AgentRunState
{
    Planned,
    AwaitingApproval,
    Running,
    Verifying,
    Succeeded,
    Partial,
    Failed,
    Denied,
    Blocked,
    Canceled,
    OutcomeUnknown
}

public enum AgentStepStatus
{
    Pending,
    AwaitingApproval,
    Running,
    Succeeded,
    Verified,
    Failed,
    VerificationFailed,
    Denied,
    Skipped,
    OutcomeUnknown,
    Canceled
}

public enum AgentAttemptStatus
{
    Intent,
    Completed,
    Failed,
    Denied,
    OutcomeUnknown,
    VerificationFailed,
    Canceled
}

public sealed record AgentStepState(
    string StepId,
    AgentStepStatus Status,
    int Attempts,
    string? ErrorCode,
    string? Verification);

public sealed record AgentAttemptRecord(
    string StepId,
    string CapabilityId,
    int AttemptNumber,
    string ArgumentsHash,
    AgentAttemptStatus Status,
    string? ErrorCode,
    DateTimeOffset CreatedUtc);

public sealed record AgentRunSnapshot(
    AgentPlan Plan,
    string PlanHash,
    AgentRunState RunState,
    List<AgentStepState> Steps,
    List<AgentAttemptRecord> Attempts);

public sealed record AgentStepReport(
    string StepId,
    string CapabilityId,
    string Description,
    string Status,
    int Attempts,
    string? ErrorCode,
    string? Verification);

public sealed record AgentExecutionReport(
    int SchemaVersion,
    string Kind,
    string TaskId,
    string RunState,
    string PlanHash,
    string Summary,
    List<AgentStepReport> Steps,
    List<string> Completed,
    List<string> Failed,
    List<string> Pending,
    List<string> AwaitingApproval)
{
    public const string ReportKind = "agent_execution";
}

public sealed record AgentExecutionOptions
{
    public int MaxAttemptsPerStep { get; init; } = 2;
    public int StepTimeoutSeconds { get; init; } = 10;
    public AgentPlanLimits Limits { get; init; } = new();
}

public sealed record AgentExecutionResult(AgentExecutionReport Report, IpcError? Error)
{
    public AgentRunState State => Enum.Parse<AgentRunState>(Report.RunState);
}
