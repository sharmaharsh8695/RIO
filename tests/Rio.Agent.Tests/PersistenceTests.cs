using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Xunit;

namespace Rio.Agent.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class PersistenceTests
{
    [Fact]
    public async Task AgentRunAndStepProgressSurviveStoreRecreation()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var submission = await repository.CreateSubmissionAsync("agent-durable", "write a file", CancellationToken.None);

            var workspace = new SandboxWorkspace();
            var orchestrator = CreateOrchestrator(database, workspace);
            var plan = Plans.Parse(Plans.Build(
                new StepSpec("s1", "workspace.write",
                    new { path = "/sandbox/out.txt", content = "durable" })));

            var result = await orchestrator.ExecuteAsync(submission.Task.TaskId, plan, CancellationToken.None);
            Assert.Equal(AgentRunState.Succeeded, result.State);

            var reopened = await new SqliteAgentExecutionStore(database)
                .LoadAsync(submission.Task.TaskId, CancellationToken.None);
            Assert.NotNull(reopened);
            Assert.Equal(result.Report.PlanHash, reopened!.PlanHash);
            Assert.Single(reopened.Plan.Steps);
            Assert.Equal(AgentStepStatus.Verified, reopened.Steps.Single().Status);
            Assert.Contains(reopened.Attempts, attempt => attempt.Status == AgentAttemptStatus.Intent);
            Assert.Contains(reopened.Attempts, attempt => attempt.Status == AgentAttemptStatus.Completed);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task CanceledAttemptStatusSurvivesCheckpointRoundTrip()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var submission = await repository.CreateSubmissionAsync("canceled-roundtrip", "read a file", CancellationToken.None);
            var taskId = submission.Task.TaskId;
            var store = new SqliteAgentExecutionStore(database);
            var plan = Plans.Parse(Plans.Build(
                new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));
            var planHash = AgentPlanHashing.HashPlan(plan);
            var stepHash = AgentPlanHashing.HashStep("workspace.read", plan.Steps.Single().Arguments);
            await store.SavePlanAsync(taskId, plan, planHash, DateTimeOffset.UtcNow, CancellationToken.None);

            var snapshot = new AgentRunSnapshot(
                plan,
                planHash,
                AgentRunState.Canceled,
                [new AgentStepState("s1", AgentStepStatus.Canceled, 1, "canceled", null)],
                [new AgentAttemptRecord("s1", "workspace.read", 1, stepHash,
                    AgentAttemptStatus.Canceled, "canceled", DateTimeOffset.UtcNow)]);
            await store.SaveSnapshotAsync(taskId, snapshot, DateTimeOffset.UtcNow, CancellationToken.None);

            var reopened = await new SqliteAgentExecutionStore(database)
                .LoadAsync(taskId, CancellationToken.None);

            Assert.NotNull(reopened);
            Assert.Equal(AgentRunState.Canceled, reopened!.RunState);
            Assert.Equal(AgentStepStatus.Canceled, reopened.Steps.Single().Status);
            var attempt = Assert.Single(reopened.Attempts);
            Assert.Equal(AgentAttemptStatus.Canceled, attempt.Status);
            Assert.Equal("canceled", attempt.ErrorCode);

            // The checkpoint uses string enum values, so existing and future readers see a
            // stable name rather than a positional integer.
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString();
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT checkpoint_json FROM Checkpoints WHERE task_id=$task;";
            command.Parameters.AddWithValue("$task", taskId);
            var checkpoint = (string?)await command.ExecuteScalarAsync();
            Assert.NotNull(checkpoint);
            Assert.Contains("\"status\":\"canceled\"", checkpoint);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task DuplicateSubmissionReusesTheSameDurableTask()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var first = await repository.CreateSubmissionAsync("same-agent-id", "same goal", CancellationToken.None);
            var repeated = await repository.CreateSubmissionAsync("same-agent-id", "same goal", CancellationToken.None);

            Assert.True(first.WasCreated);
            Assert.False(repeated.WasCreated);
            Assert.Equal(first.Task.TaskId, repeated.Task.TaskId);

            var workspace = new SandboxWorkspace();
            var orchestrator = CreateOrchestrator(database, workspace);
            var plan = Plans.Parse(Plans.Build(
                new StepSpec("s1", "workspace.write",
                    new { path = "/sandbox/out.txt", content = "once" })));
            var result = await orchestrator.ExecuteAsync(first.Task.TaskId, plan, CancellationToken.None);

            Assert.Equal(AgentRunState.Succeeded, result.State);
            var snapshot = await new SqliteAgentExecutionStore(database)
                .LoadAsync(first.Task.TaskId, CancellationToken.None);
            Assert.NotNull(snapshot);
            Assert.Equal(first.Task.TaskId, snapshot!.Plan.Steps.Count == 1 ? first.Task.TaskId : "unexpected");
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    [Fact]
    public async Task FailedTaskRetainsItsStructuredAgentReport()
    {
        var path = NewDatabasePath();
        try
        {
            var database = new SqliteDatabase(path);
            await database.InitializeAsync(CancellationToken.None);
            var repository = new SqliteTaskRepository(database);
            var submission = await repository.CreateSubmissionAsync("failed-report", "fail visibly", CancellationToken.None);
            await repository.TryClaimNextQueuedAsync(CancellationToken.None);

            using var report = JsonDocument.Parse(
                """{"schemaVersion":1,"kind":"agent_execution","taskId":"t","runState":"Failed","planHash":"h","summary":"s","steps":[],"completed":[],"failed":["s1"],"pending":[],"awaitingApproval":[]}""");
            await repository.CompleteAsync(submission.Task.TaskId, TaskState.Failed,
                report.RootElement.Clone(), new IpcError("step_failed", "A step failed."), CancellationToken.None);

            var stored = await repository.GetTaskAsync(submission.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.Failed, stored?.State);
            Assert.Equal("agent_execution", stored?.Result?.GetProperty("kind").GetString());
            Assert.Equal("step_failed", stored?.Error?.Code);
        }
        finally
        {
            DeleteTestDatabase(path);
        }
    }

    private static AgentOrchestrator CreateOrchestrator(SqliteDatabase database, SandboxWorkspace workspace) =>
        new(
            SandboxCapabilityPack.CreateRegistry(),
            SandboxCapabilityPack.CreateAdapters(workspace),
            SandboxCapabilityPack.CreateVerifiers(workspace),
            new DeterministicPolicyEvaluator(new AgentPolicyOptions()),
            new NoApprovalGate(),
            new SqliteAgentExecutionStore(database),
            new AgentExecutionOptions(),
            new SystemAgentClock());

    private static string NewDatabasePath() =>
        Path.Combine(Path.GetTempPath(), $"rio-agent-test-{Guid.NewGuid():N}", "state.db");

    private static void DeleteTestDatabase(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
