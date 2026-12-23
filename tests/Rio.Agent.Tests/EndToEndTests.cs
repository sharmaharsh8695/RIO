using System.Text.Json;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Xunit;

namespace Rio.Agent.Tests;

/// <summary>
/// Layer 4: end-to-end workflow tests. They compose the real planner, strict validator,
/// deterministic orchestrator, sandbox capability pack and SQLite execution store. Only the
/// model transport is replaced with a predefined response, so a failure here is a runtime
/// or integration defect rather than an unmeasured model limitation.
/// </summary>
[Trait("Layer", "4-EndToEnd")]
public sealed class EndToEndTests
{
    [Fact]
    public async Task GoalBecomesAValidatedPlanAndAVerifiedDurableResult()
    {
        var path = NewDatabasePath();
        try
        {
            var database = await CreateDatabaseAsync(path);
            var repository = new SqliteTaskRepository(database);
            var submission = await repository.CreateSubmissionAsync(
                $"e2e-{Guid.NewGuid():N}", "Write a short report into the sandbox.", CancellationToken.None);
            var claimed = await repository.TryClaimNextQueuedAsync(CancellationToken.None);
            Assert.Equal(submission.Task.TaskId, claimed!.TaskId);

            var workspace = new SandboxWorkspace();
            var planJson = Plans.Build(
                new StepSpec("list", "workspace.list", new { path = "/sandbox" }),
                new StepSpec(
                    "write", "workspace.write",
                    new { path = "/sandbox/report.md", content = "Sandbox report." },
                    ["list"]));
            var planner = new ModelAgentPlanner(
                new ScriptedProvider(ModelGeneration.Success(planJson)),
                "test-model", SandboxCapabilityPack.CreateRegistry());

            var proposal = await planner.ProposeAsync(
                claimed.InputText, claimed.TaskId, DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);
            Assert.Null(proposal.Error);
            Assert.NotNull(proposal.Plan);

            var orchestrator = CreateOrchestrator(database, workspace);
            var execution = await orchestrator.ExecuteAsync(
                claimed.TaskId, proposal.Plan!, CancellationToken.None);
            Assert.Equal(AgentRunState.Succeeded, execution.State);
            Assert.Equal(["list", "write"], execution.Report.Completed);
            Assert.True(workspace.TryRead("/sandbox/report.md", out var content));
            Assert.Equal("Sandbox report.", content);

            var completed = await repository.CompleteAsync(
                claimed.TaskId,
                TaskState.Succeeded,
                JsonSerializer.SerializeToElement(execution.Report, ContractJson.Options),
                execution.Error,
                CancellationToken.None);

            Assert.Equal(TaskState.Succeeded, completed.State);
            Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
            Assert.Equal("Succeeded", completed.Result?.GetProperty("runState").GetString());

            var snapshot = await new SqliteAgentExecutionStore(database)
                .LoadAsync(claimed.TaskId, CancellationToken.None);
            Assert.NotNull(snapshot);
            Assert.Equal(AgentStepStatus.Succeeded,
                snapshot!.Steps.Single(step => step.StepId == "list").Status);
            Assert.Equal(AgentStepStatus.Verified,
                snapshot.Steps.Single(step => step.StepId == "write").Status);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task ModelProposedDestructiveActionIsBlockedByRuntimePolicy()
    {
        var path = NewDatabasePath();
        try
        {
            var database = await CreateDatabaseAsync(path);
            var repository = new SqliteTaskRepository(database);
            await repository.CreateSubmissionAsync(
                $"denied-{Guid.NewGuid():N}", "Delete a sandbox file.", CancellationToken.None);
            var claimed = await repository.TryClaimNextQueuedAsync(CancellationToken.None);
            var workspace = new SandboxWorkspace();
            var plan = Plans.Parse(Plans.Build(
                new StepSpec("delete", "workspace.delete", new { path = "/sandbox/notes.txt" })));
            var orchestrator = CreateOrchestrator(database, workspace);

            var execution = await orchestrator.ExecuteAsync(claimed!.TaskId, plan, CancellationToken.None);

            Assert.Equal(AgentRunState.Denied, execution.State);
            Assert.Equal("action_denied", execution.Error?.Code);
            Assert.Equal(["delete"], execution.Report.Failed);
            Assert.True(workspace.Exists("/sandbox/notes.txt"));

            var snapshot = await new SqliteAgentExecutionStore(database)
                .LoadAsync(claimed.TaskId, CancellationToken.None);
            Assert.Equal(AgentStepStatus.Denied, snapshot!.Steps.Single().Status);
            Assert.DoesNotContain(snapshot.Attempts,
                attempt => attempt.Status == AgentAttemptStatus.Intent ||
                    attempt.Status == AgentAttemptStatus.Completed);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task InvalidModelPlanIsRejectedBeforeAnySideEffect()
    {
        var workspace = new SandboxWorkspace();
        var invalidPlan = Plans.Build(
            new StepSpec("send", "email.send", new { recipient = "person@example.invalid", body = "Hello" }));
        var planner = new ModelAgentPlanner(
            new ScriptedProvider(
                ModelGeneration.Success(invalidPlan),
                ModelGeneration.Success(invalidPlan)),
            "test-model", SandboxCapabilityPack.CreateRegistry());

        var proposal = await planner.ProposeAsync(
            "Send an email.", "e2e-invalid",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(proposal.Plan);
        Assert.Equal("unsupported_capability", proposal.Error?.Code);
        Assert.Equal(2, proposal.Attempts);
        Assert.False(workspace.Exists("/sandbox/report.md"));
    }

    [Fact]
    public async Task ApprovalResumeReusesPersistedProgressAndExecutesTheWriteOnce()
    {
        var path = NewDatabasePath();
        try
        {
            var database = await CreateDatabaseAsync(path);
            var repository = new SqliteTaskRepository(database);
            await repository.CreateSubmissionAsync(
                $"resume-{Guid.NewGuid():N}", "Write an approved sandbox file.", CancellationToken.None);
            var claimed = await repository.TryClaimNextQueuedAsync(CancellationToken.None);
            var workspace = new SandboxWorkspace();
            var plan = Plans.Parse(Plans.Build(
                new StepSpec("list", "workspace.list", new { path = "/sandbox" }),
                new StepSpec(
                    "write", "workspace.write",
                    new { path = "/sandbox/approved.txt", content = "approved" },
                    ["list"])));
            var options = new AgentPolicyOptions { AutoApproveReversibleLocal = false };

            var first = CreateOrchestrator(
                database, workspace, options, new NoApprovalGate(), new CountingAdapterDecorator(workspace));
            var firstResult = await first.ExecuteAsync(claimed!.TaskId, plan, CancellationToken.None);

            Assert.Equal(AgentRunState.AwaitingApproval, firstResult.State);
            Assert.Equal(["list"], firstResult.Report.Completed);
            Assert.Equal(["write"], firstResult.Report.AwaitingApproval);
            Assert.False(workspace.Exists("/sandbox/approved.txt"));
            Assert.Equal(1, first.Adapters.CallCount("workspace.list"));
            Assert.Equal(0, first.Adapters.CallCount("workspace.write"));

            // A fresh store and orchestrator simulate a process restart against the same
            // durable task and the same external sandbox.
            var second = CreateOrchestrator(
                database, workspace, options,
                new StubApprovalGate(ApprovalAvailability.Approved),
                new CountingAdapterDecorator(workspace));
            var secondResult = await second.ExecuteAsync(claimed!.TaskId, plan, CancellationToken.None);

            Assert.Equal(AgentRunState.Succeeded, secondResult.State);
            Assert.Equal(["list", "write"], secondResult.Report.Completed);
            Assert.Equal(0, second.Adapters.CallCount("workspace.list"));
            Assert.Equal(1, second.Adapters.CallCount("workspace.write"));
            Assert.True(workspace.TryRead("/sandbox/approved.txt", out var content));
            Assert.Equal("approved", content);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    private static async Task<SqliteDatabase> CreateDatabaseAsync(string path)
    {
        var database = new SqliteDatabase(path);
        await database.InitializeAsync(CancellationToken.None);
        return database;
    }

    private static TestOrchestratorHarness CreateOrchestrator(
        SqliteDatabase database,
        SandboxWorkspace workspace,
        AgentPolicyOptions? policyOptions = null,
        IApprovalGate? approvalGate = null,
        CountingAdapterDecorator? adapters = null)
    {
        adapters ??= new CountingAdapterDecorator(workspace);
        var orchestrator = new AgentOrchestrator(
            SandboxCapabilityPack.CreateRegistry(),
            adapters,
            SandboxCapabilityPack.CreateVerifiers(workspace),
            new DeterministicPolicyEvaluator(policyOptions ?? new AgentPolicyOptions()),
            approvalGate ?? new NoApprovalGate(),
            new SqliteAgentExecutionStore(database),
            new AgentExecutionOptions(),
            new SystemAgentClock());
        return new TestOrchestratorHarness(orchestrator, adapters);
    }

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"rio-agent-e2e-{Guid.NewGuid():N}", "state.db");

    private static void DeleteTestDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

internal sealed record TestOrchestratorHarness(
    AgentOrchestrator Orchestrator,
    CountingAdapterDecorator Adapters)
{
    public Task<AgentExecutionResult> ExecuteAsync(
        string taskId,
        AgentPlan plan,
        CancellationToken cancellationToken) =>
        Orchestrator.ExecuteAsync(taskId, plan, cancellationToken);
}

/// <summary>
/// Counts invocations per capability while delegating to the real sandbox adapters, so an
/// end-to-end test can prove that a resumed run did not replay an earlier side effect.
/// </summary>
internal sealed class CountingAdapterDecorator : ICapabilityAdapterRegistry
{
    private readonly ICapabilityAdapterRegistry _inner;
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);

    public CountingAdapterDecorator(SandboxWorkspace workspace)
    {
        _inner = SandboxCapabilityPack.CreateAdapters(workspace);
    }

    public int CallCount(string capabilityId) =>
        _counts.TryGetValue(capabilityId, out var count) ? count : 0;

    public bool TryGet(string capabilityId, out ICapabilityAdapter adapter)
    {
        if (!_inner.TryGet(capabilityId, out var inner))
        {
            adapter = null!;
            return false;
        }

        adapter = new CountingAdapter(capabilityId, inner, this);
        return true;
    }

    private void Record(string capabilityId)
    {
        _counts[capabilityId] = CallCount(capabilityId) + 1;
    }

    private sealed class CountingAdapter(
        string capabilityId,
        ICapabilityAdapter inner,
        CountingAdapterDecorator owner) : ICapabilityAdapter
    {
        public string CapabilityId => capabilityId;

        public Task<CapabilityExecutionResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            owner.Record(capabilityId);
            return inner.ExecuteAsync(invocation, cancellationToken);
        }
    }
}
