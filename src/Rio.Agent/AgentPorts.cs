namespace Rio.Agent;

public interface IAgentClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemAgentClock : IAgentClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public interface IAgentExecutionStore
{
    Task<AgentRunSnapshot?> LoadAsync(string taskId, CancellationToken cancellationToken);

    Task SavePlanAsync(
        string taskId,
        AgentPlan plan,
        string planHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task SaveSnapshotAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task AppendAuditAsync(
        string taskId,
        string eventType,
        string detailsJson,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public enum PolicyDecision
{
    Allow,
    RequireApproval,
    Deny
}

public sealed record PolicyOutcome(PolicyDecision Decision, string ReasonCode);

public interface IPolicyEvaluator
{
    PolicyOutcome Evaluate(CapabilityDescriptor descriptor, System.Text.Json.JsonElement arguments);
}

public enum ApprovalAvailability
{
    Approved,
    Denied,
    NotProvided
}

public sealed record ApprovalRequest(
    string TaskId,
    string StepId,
    string CapabilityId,
    string ArgumentsHash,
    RiskClass Risk);

public interface IApprovalGate
{
    Task<ApprovalAvailability> CheckAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken);
}

/// <summary>
/// Default runtime gate: no approval channel is configured in Phase 3, so approval-required
/// actions remain unapproved. Actions that policy denies never reach this gate.
/// </summary>
public sealed class NoApprovalGate : IApprovalGate
{
    public Task<ApprovalAvailability> CheckAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken) =>
        Task.FromResult(ApprovalAvailability.NotProvided);
}
