using System.Text.Json;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;

namespace Rio.Agent.Tests;

internal static class Plans
{
    public static string Build(params StepSpec[] steps) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "action_plan",
            summary = "Test plan",
            steps = steps.Select(step => new
            {
                stepId = step.StepId,
                capabilityId = step.CapabilityId,
                arguments = step.Arguments,
                description = step.Description ?? "Step " + step.StepId,
                dependsOn = step.DependsOn ?? [],
                expectedOutcome = step.ExpectedOutcome ?? "Expected " + step.StepId
            })
        });

    public static AgentPlan Parse(string json, AgentPlanLimits? limits = null)
    {
        var validation = AgentPlanValidator.Validate(json, SandboxCapabilityPack.CreateRegistry(), limits);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"{validation.ErrorCode}: {validation.ErrorMessage}");
        }

        return validation.Plan!;
    }
}

internal sealed record StepSpec(
    string StepId,
    string CapabilityId,
    object Arguments,
    string[]? DependsOn = null,
    string? Description = null,
    string? ExpectedOutcome = null);

internal sealed class ScriptedProvider(params ModelGeneration[] responses) : IModelProvider
{
    public int CallCount { get; private set; }

    public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

    public Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (responses.Length == 0)
        {
            throw new InvalidOperationException("No scripted response was configured.");
        }

        var response = responses[Math.Min(CallCount, responses.Length - 1)];
        CallCount++;
        return Task.FromResult(response);
    }
}

internal sealed class StubAdapter(
    string capabilityId,
    Func<CapabilityInvocation, CancellationToken, Task<CapabilityExecutionResult>> handler) : ICapabilityAdapter
{
    public string CapabilityId => capabilityId;

    public int CallCount { get; private set; }

    public List<CapabilityInvocation> Invocations { get; } = [];

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        CallCount++;
        Invocations.Add(invocation);
        return handler(invocation, cancellationToken);
    }
}

internal sealed class StubVerifier(string capabilityId, VerificationResult result) : IStepVerifier
{
    public string CapabilityId => capabilityId;

    public Task<VerificationResult> VerifyAsync(
        CapabilityInvocation invocation,
        CapabilityExecutionResult execution,
        CancellationToken cancellationToken) =>
        Task.FromResult(result);
}

internal sealed class DelegateVerifier(
    string capabilityId,
    Func<CapabilityInvocation, CancellationToken, Task<VerificationResult>> handler) : IStepVerifier
{
    public string CapabilityId => capabilityId;

    public Task<VerificationResult> VerifyAsync(
        CapabilityInvocation invocation,
        CapabilityExecutionResult result,
        CancellationToken cancellationToken) =>
        handler(invocation, cancellationToken);
}

internal sealed class StubApprovalGate(ApprovalAvailability availability) : IApprovalGate
{
    public int Calls { get; private set; }

    public Task<ApprovalAvailability> CheckAsync(
        ApprovalRequest request,
        CancellationToken cancellationToken)
    {
        Calls++;
        return Task.FromResult(availability);
    }
}

internal sealed class TestClock : IAgentClock
{
    public DateTimeOffset UtcNow { get; set; } = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
}

internal sealed class InMemoryAgentExecutionStore : IAgentExecutionStore
{
    private readonly Dictionary<string, AgentRunSnapshot> _snapshots = new(StringComparer.Ordinal);

    public List<(string TaskId, string EventType, string Details)> Audits { get; } = [];

    public Task<AgentRunSnapshot?> LoadAsync(string taskId, CancellationToken cancellationToken) =>
        Task.FromResult(_snapshots.TryGetValue(taskId, out var snapshot) ? Clone(snapshot) : null);

    public Task SavePlanAsync(
        string taskId,
        AgentPlan plan,
        string planHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        _snapshots[taskId] = new AgentRunSnapshot(
            plan,
            planHash,
            AgentRunState.Planned,
            plan.Steps.Select(step => new AgentStepState(step.StepId, AgentStepStatus.Pending, 0, null, null)).ToList(),
            []);
        return Task.CompletedTask;
    }

    public Task SaveSnapshotAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        _snapshots[taskId] = Clone(snapshot);
        return Task.CompletedTask;
    }

    public Task AppendAuditAsync(
        string taskId,
        string eventType,
        string detailsJson,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        Audits.Add((taskId, eventType, detailsJson));
        return Task.CompletedTask;
    }

    private static AgentRunSnapshot Clone(AgentRunSnapshot snapshot) =>
        snapshot with
        {
            Plan = snapshot.Plan with
            {
                Steps = snapshot.Plan.Steps
                    .Select(step => step with
                    {
                        Arguments = step.Arguments.Clone(),
                        DependsOn = step.DependsOn.ToList()
                    })
                    .ToList()
            },
            Steps = snapshot.Steps.ToList(),
            Attempts = snapshot.Attempts.ToList()
        };
}

/// <summary>
/// Wraps a store and cancels the supplied token immediately after a specific audit event is
/// durably appended. This reproduces a cancellation that arrives after the intent audit but
/// before the adapter is invoked.
/// </summary>
internal sealed class CancelingExecutionStore(
    IAgentExecutionStore inner,
    CancellationTokenSource cancellation,
    string cancelAfterAuditEventType) : IAgentExecutionStore
{
    public Task<AgentRunSnapshot?> LoadAsync(string taskId, CancellationToken cancellationToken) =>
        inner.LoadAsync(taskId, cancellationToken);

    public Task SavePlanAsync(
        string taskId,
        AgentPlan plan,
        string planHash,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        inner.SavePlanAsync(taskId, plan, planHash, now, cancellationToken);

    public Task SaveSnapshotAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        inner.SaveSnapshotAsync(taskId, snapshot, now, cancellationToken);

    public async Task AppendAuditAsync(
        string taskId,
        string eventType,
        string detailsJson,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await inner.AppendAuditAsync(taskId, eventType, detailsJson, now, cancellationToken);
        if (string.Equals(eventType, cancelAfterAuditEventType, StringComparison.Ordinal))
        {
            cancellation.Cancel();
        }
    }
}

internal static class TestOrchestrator
{
    public static AgentOrchestrator Create(
        IAgentExecutionStore store,
        ICapabilityAdapterRegistry adapters,
        IVerifierRegistry? verifiers = null,
        IPolicyEvaluator? policy = null,
        IApprovalGate? approvalGate = null,
        AgentExecutionOptions? options = null,
        IAgentClock? clock = null) =>
        new(
            SandboxCapabilityPack.CreateRegistry(),
            adapters,
            verifiers ?? new VerifierRegistry([]),
            policy ?? new DeterministicPolicyEvaluator(new AgentPolicyOptions()),
            approvalGate ?? new NoApprovalGate(),
            store,
            options ?? new AgentExecutionOptions(),
            clock ?? new TestClock());

    public static CapabilityExecutionResult Succeeded() =>
        CapabilityExecutionResult.Succeeded(JsonSerializer.SerializeToElement(new { ok = true }));
}
