using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Rio.Providers.Ollama;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

/// <summary>
/// Layer 3: model-runtime integration. These tests use the real Ollama HTTP adapter with a
/// fake transport so the provider parsing, prompt construction, strict plan validation,
/// deterministic execution and durability paths are all exercised without a live model.
/// </summary>
[Trait("Layer", "3-ModelRuntimeIntegration")]
public sealed class AgentModelRuntimeIntegrationTests
{
    [Fact]
    public async Task ProviderPlanIsValidatedAndExecutedByTheRealRuntime()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var submission = await repository.CreateSubmissionAsync(
                $"provider-{Guid.NewGuid():N}", "Write a sandbox report.", CancellationToken.None);
            var claimed = await repository.TryClaimNextQueuedAsync(CancellationToken.None);

            var planJson = BuildPlan(
                new
                {
                    stepId = "write",
                    capabilityId = "workspace.write",
                    arguments = new { path = "/sandbox/provider.txt", content = "from provider" },
                    description = "Write the report.",
                    dependsOn = Array.Empty<string>(),
                    expectedOutcome = "The file exists with the requested content."
                });
            var handler = new FakeOllamaHandler([planJson]);
            var workspace = new SandboxWorkspace();
            var planner = new ModelAgentPlanner(
                CreateProvider(handler), "qwen3.5:4b", SandboxCapabilityPack.CreateRegistry());

            var proposal = await planner.ProposeAsync(
                claimed!.InputText, claimed.TaskId, DateTimeOffset.UtcNow.AddSeconds(20), CancellationToken.None);
            Assert.Null(proposal.Error);
            Assert.NotNull(proposal.Plan);
            Assert.Contains("workspace.write", handler.RequestBodies.Single(), StringComparison.Ordinal);

            var orchestrator = CreateOrchestrator(database, workspace);
            var execution = await orchestrator.ExecuteAsync(
                claimed.TaskId, proposal.Plan!, CancellationToken.None);

            Assert.Equal(AgentRunState.Succeeded, execution.State);
            Assert.Equal(["write"], execution.Report.Completed);
            Assert.True(workspace.TryRead("/sandbox/provider.txt", out var content));
            Assert.Equal("from provider", content);
            Assert.Equal("Verified", execution.Report.Steps.Single().Status);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task ProviderPlanWithAnUnknownCapabilityIsRejectedBeforeExecution()
    {
        var planJson = BuildPlan(
            new
            {
                stepId = "send",
                capabilityId = "email.send",
                arguments = new { recipient = "person@example.invalid", body = "Hello" },
                description = "Send a message.",
                dependsOn = Array.Empty<string>(),
                expectedOutcome = "The message is sent."
            });
        var handler = new FakeOllamaHandler([planJson, planJson]);
        var planner = new ModelAgentPlanner(
            CreateProvider(handler), "qwen3.5:4b", SandboxCapabilityPack.CreateRegistry());

        var proposal = await planner.ProposeAsync(
            "Send an email.", "provider-invalid",
            DateTimeOffset.UtcNow.AddSeconds(20), CancellationToken.None);

        Assert.Null(proposal.Plan);
        Assert.Equal("unsupported_capability", proposal.Error?.Code);
        Assert.Equal(2, proposal.Attempts);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task ProviderHttpFailureIsASeparateTypedErrorAndRunsNothing()
    {
        var handler = new FailingOllamaHandler(HttpStatusCode.ServiceUnavailable);
        var planner = new ModelAgentPlanner(
            CreateProvider(handler), "qwen3.5:4b", SandboxCapabilityPack.CreateRegistry());

        var proposal = await planner.ProposeAsync(
            "Do something.", "provider-down",
            DateTimeOffset.UtcNow.AddSeconds(20), CancellationToken.None);

        Assert.Null(proposal.Plan);
        Assert.Equal("provider_unavailable", proposal.Error?.Code);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task AgentWorkerCompletesAQueuedGoalEndToEnd()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var workspace = new SandboxWorkspace();
            var planJson = BuildPlan(
                new
                {
                    stepId = "write",
                    capabilityId = "workspace.write",
                    arguments = new { path = "/sandbox/worker.txt", content = "worker output" },
                    description = "Write the worker report.",
                    dependsOn = Array.Empty<string>(),
                    expectedOutcome = "The file exists with the requested content."
                });
            var planner = new ModelAgentPlanner(
                CreateProvider(new FakeOllamaHandler([planJson])),
                "qwen3.5:4b",
                SandboxCapabilityPack.CreateRegistry());
            var worker = new AgentTaskWorker(
                repository, planner, CreateOrchestrator(database, workspace),
                NullLogger<AgentTaskWorker>.Instance);

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"worker-{Guid.NewGuid():N}", "Write the worker report.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Succeeded, completed.State);
                Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
                Assert.True(workspace.TryRead("/sandbox/worker.txt", out var content));
                Assert.Equal("worker output", content);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerMarksADeniedRunFailedWithAReport()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var workspace = new SandboxWorkspace();
            var planJson = BuildPlan(
                new
                {
                    stepId = "delete",
                    capabilityId = "workspace.delete",
                    arguments = new { path = "/sandbox/notes.txt" },
                    description = "Delete the seed note.",
                    dependsOn = Array.Empty<string>(),
                    expectedOutcome = "The note is deleted."
                });
            var worker = CreateWorker(database, workspace, new FakeOllamaHandler([planJson]));

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"denied-{Guid.NewGuid():N}", "Delete the sandbox note.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("action_denied", completed.Error?.Code);
                Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
                Assert.Equal("Denied", completed.Result?.GetProperty("runState").GetString());
                Assert.True(workspace.Exists("/sandbox/notes.txt"));
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerMarksApprovalRequiredAsFailedWithoutWriting()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var workspace = new SandboxWorkspace();
            var planJson = BuildPlan(
                new
                {
                    stepId = "write",
                    capabilityId = "workspace.write",
                    arguments = new { path = "/sandbox/needs-approval.txt", content = "x" },
                    description = "Write an approval-gated file.",
                    dependsOn = Array.Empty<string>(),
                    expectedOutcome = "The file exists."
                });
            var planner = new ModelAgentPlanner(
                CreateProvider(new FakeOllamaHandler([planJson])),
                "qwen3.5:4b",
                SandboxCapabilityPack.CreateRegistry());
            var orchestrator = CreateOrchestrator(
                database, workspace,
                new AgentPolicyOptions { AutoApproveReversibleLocal = false });
            var worker = new AgentTaskWorker(
                repository, planner, orchestrator, NullLogger<AgentTaskWorker>.Instance);

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"approval-{Guid.NewGuid():N}", "Write an approval-gated file.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("approval_required", completed.Error?.Code);
                Assert.Equal("AwaitingApproval", completed.Result?.GetProperty("runState").GetString());
                Assert.False(workspace.Exists("/sandbox/needs-approval.txt"));
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerMarksProviderFailureAsFailedWithoutASideEffect()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var workspace = new SandboxWorkspace();
            var worker = CreateWorker(
                database, workspace, new FailingOllamaHandler(HttpStatusCode.ServiceUnavailable));

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"down-{Guid.NewGuid():N}", "Do something.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("provider_unavailable", completed.Error?.Code);
                Assert.Null(completed.Result);
                Assert.True(workspace.Exists("/sandbox/notes.txt"));
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerPersistsAnOutcomeUnknownReportFromTheOrchestrator()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var planner = new ModelAgentPlanner(
                CreateProvider(new FakeOllamaHandler([BuildWritePlan("/sandbox/uncertain.txt")])),
                "qwen3.5:4b",
                SandboxCapabilityPack.CreateRegistry());
            var orchestrator = new StubOrchestrator(taskId => new AgentExecutionResult(
                new AgentExecutionReport(1, AgentExecutionReport.ReportKind, taskId,
                    AgentRunState.OutcomeUnknown.ToString(), "hash", "uncertain plan", [], [], [], [], []),
                new IpcError("outcome_unknown", "A side effect has an uncertain outcome.")));
            var worker = new AgentTaskWorker(
                repository, planner, orchestrator, NullLogger<AgentTaskWorker>.Instance);

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"uncertain-{Guid.NewGuid():N}", "Write something.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("outcome_unknown", completed.Error?.Code);
                Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
                Assert.Equal("OutcomeUnknown", completed.Result?.GetProperty("runState").GetString());
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerPersistsOutcomeUnknownWhenTheAdapterThrows()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var adapter = new ThrowingAdapter("workspace.write");
            var orchestrator = CreateOrchestratorWithAdapter(database, adapter);
            var worker = CreateWorker(database, orchestrator, BuildWritePlan("/sandbox/throwing.txt"));

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"adapter-throw-{Guid.NewGuid():N}", "Write the report.", CancellationToken.None);
                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("outcome_unknown", completed.Error?.Code);
                Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
                Assert.Equal("OutcomeUnknown", completed.Result?.GetProperty("runState").GetString());
                Assert.Equal(1, adapter.CallCount);

                var snapshot = await new SqliteAgentExecutionStore(database)
                    .LoadAsync(submission.Task.TaskId, CancellationToken.None);
                Assert.Equal(AgentRunState.OutcomeUnknown, snapshot!.RunState);
                Assert.Equal(AgentStepStatus.OutcomeUnknown, snapshot.Steps.Single().Status);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerDoesNotReportASideEffectAsSimplyCanceled()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var adapter = new BlockingAdapter("workspace.write");
            var orchestrator = CreateOrchestratorWithAdapter(database, adapter);
            var worker = CreateWorker(database, orchestrator, BuildWritePlan("/sandbox/cancel-side.txt"));

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"cancel-side-{Guid.NewGuid():N}", "Write the report.", CancellationToken.None);
                await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await repository.RequestCancellationAsync(submission.Task.TaskId, CancellationToken.None);

                var completed = await WaitForTerminalAsync(
                    repository, submission.Task.TaskId, TimeSpan.FromSeconds(15));

                Assert.Equal(TaskState.Failed, completed.State);
                Assert.Equal("outcome_unknown", completed.Error?.Code);
                Assert.Equal("agent_execution", completed.Result?.GetProperty("kind").GetString());
                Assert.Equal("OutcomeUnknown", completed.Result?.GetProperty("runState").GetString());
                Assert.Equal(1, adapter.CallCount);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task AgentWorkerPreservesDurableUncertainStateOnHostShutdown()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var adapter = new BlockingAdapter("workspace.write");
            var orchestrator = CreateOrchestratorWithAdapter(database, adapter);
            var worker = CreateWorker(database, orchestrator, BuildWritePlan("/sandbox/shutdown.txt"));
            var store = new SqliteAgentExecutionStore(database);

            await worker.StartAsync(CancellationToken.None);
            try
            {
                var submission = await repository.CreateSubmissionAsync(
                    $"shutdown-{Guid.NewGuid():N}", "Write the report.", CancellationToken.None);
                await adapter.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                await worker.StopAsync(CancellationToken.None);

                var running = await repository.GetTaskAsync(submission.Task.TaskId, CancellationToken.None);
                Assert.Equal(TaskState.Running, running?.State);
                var persisted = await store.LoadAsync(submission.Task.TaskId, CancellationToken.None);
                Assert.Equal(AgentRunState.OutcomeUnknown, persisted?.RunState);
                Assert.Equal(AgentStepStatus.OutcomeUnknown, persisted!.Steps.Single().Status);

                await repository.RecoverAfterUncleanShutdownAsync(CancellationToken.None);
                var recovered = await repository.GetTaskAsync(submission.Task.TaskId, CancellationToken.None);
                Assert.Equal(TaskState.Interrupted, recovered?.State);
                Assert.Null(recovered?.Result);
                var afterRecovery = await store.LoadAsync(submission.Task.TaskId, CancellationToken.None);
                Assert.Equal(AgentRunState.OutcomeUnknown, afterRecovery?.RunState);
                Assert.Equal(AgentStepStatus.OutcomeUnknown, afterRecovery!.Steps.Single().Status);
                Assert.Equal(1, adapter.CallCount);
            }
            finally
            {
                await worker.StopAsync(CancellationToken.None);
                worker.Dispose();
            }
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact(Skip = "Opt-in live-model check. Requires local Ollama with an approved model; " +
        "model capability evidence is produced by tools/Rio.AgentEval and is never a prerequisite " +
        "for the deterministic runtime tests.")]
    public void LiveModelPlanningIsOptIn()
    {
        // Intentionally empty: this test documents the Layer 2 boundary. Live capability
        // measurement runs through tools/Rio.AgentEval, not the deterministic test suite.
    }

    private static AgentTaskWorker CreateWorker(
        SqliteDatabase database,
        SandboxWorkspace workspace,
        HttpMessageHandler handler)
    {
        var planner = new ModelAgentPlanner(
            CreateProvider(handler),
            "qwen3.5:4b",
            SandboxCapabilityPack.CreateRegistry());
        return new AgentTaskWorker(
            new SqliteTaskRepository(database),
            planner,
            CreateOrchestrator(database, workspace),
            NullLogger<AgentTaskWorker>.Instance);
    }

    private static AgentOrchestrator CreateOrchestrator(
        SqliteDatabase database,
        SandboxWorkspace workspace,
        AgentPolicyOptions? policy = null) =>
        new(
            SandboxCapabilityPack.CreateRegistry(),
            SandboxCapabilityPack.CreateAdapters(workspace),
            SandboxCapabilityPack.CreateVerifiers(workspace),
            new DeterministicPolicyEvaluator(policy ?? new AgentPolicyOptions()),
            new NoApprovalGate(),
            new SqliteAgentExecutionStore(database),
            new AgentExecutionOptions(),
            new SystemAgentClock());

    private static AgentOrchestrator CreateOrchestratorWithAdapter(
        SqliteDatabase database,
        ICapabilityAdapter adapter) =>
        new(
            SandboxCapabilityPack.CreateRegistry(),
            new CapabilityAdapterRegistry([adapter]),
            SandboxCapabilityPack.CreateVerifiers(new SandboxWorkspace()),
            new DeterministicPolicyEvaluator(new AgentPolicyOptions()),
            new NoApprovalGate(),
            new SqliteAgentExecutionStore(database),
            new AgentExecutionOptions(),
            new SystemAgentClock());

    private static AgentTaskWorker CreateWorker(
        SqliteDatabase database,
        IAgentOrchestrator orchestrator,
        string planJson)
    {
        var planner = new ModelAgentPlanner(
            CreateProvider(new FakeOllamaHandler([planJson])),
            "qwen3.5:4b",
            SandboxCapabilityPack.CreateRegistry());
        return new AgentTaskWorker(
            new SqliteTaskRepository(database),
            planner,
            orchestrator,
            NullLogger<AgentTaskWorker>.Instance);
    }

    private static OllamaModelProvider CreateProvider(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://127.0.0.1:11434/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        return new OllamaModelProvider(client, new OllamaOptions { Enabled = true });
    }

    private static string BuildPlan(params object[] steps) =>
        JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "action_plan",
            summary = "Provider plan",
            steps
        });

    private static string BuildWritePlan(string path) =>
        BuildPlan(new
        {
            stepId = "write",
            capabilityId = "workspace.write",
            arguments = new { path, content = "x" },
            description = "Write the requested file.",
            dependsOn = Array.Empty<string>(),
            expectedOutcome = "The file exists with the requested content."
        });

    private static async Task<TaskDocument> WaitForTerminalAsync(
        ITaskRepository repository,
        string taskId,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var task = await repository.GetTaskAsync(taskId, CancellationToken.None);
            if (task is not null && TaskStateMachine.IsTerminal(task.State))
            {
                return task;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50));
        }

        throw new TimeoutException("The agent task did not reach a terminal state within the test timeout.");
    }

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"rio-agent-integration-{Guid.NewGuid():N}", "state.db");

    private static void DeleteTestDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private sealed class ThrowingAdapter(string capabilityId) : ICapabilityAdapter
    {
        public string CapabilityId => capabilityId;

        public int CallCount { get; private set; }

        public Task<CapabilityExecutionResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            CallCount++;
            throw new InvalidOperationException(
                "Simulated adapter failure after a possible side effect.");
        }
    }

    private sealed class BlockingAdapter(string capabilityId) : ICapabilityAdapter
    {
        public string CapabilityId => capabilityId;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int CallCount { get; private set; }

        public async Task<CapabilityExecutionResult> ExecuteAsync(
            CapabilityInvocation invocation,
            CancellationToken cancellationToken)
        {
            CallCount++;
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return CapabilityExecutionResult.Succeeded();
        }
    }

    private sealed class StubOrchestrator(Func<string, AgentExecutionResult> factory) : IAgentOrchestrator
    {
        public Task<AgentExecutionResult> ExecuteAsync(
            string taskId,
            AgentPlan plan,
            CancellationToken cancellationToken) =>
            Task.FromResult(factory(taskId));
    }

    private sealed class FakeOllamaHandler(string[] planJson) : HttpMessageHandler
    {
        private int _index;

        public List<string> RequestBodies { get; } = [];

        public int RequestCount => _index;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is not null)
            {
                RequestBodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            }

            var response = planJson[Math.Min(_index, planJson.Length - 1)];
            _index++;
            var body = JsonSerializer.Serialize(new { response, done = true }) + "\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/x-ndjson")
            };
        }
    }

    private sealed class FailingOllamaHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(statusCode));
        }
    }
}
