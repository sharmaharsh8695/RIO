using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

public sealed class TaskWorkerCancellationTests
{
    [Fact]
    public async Task WorkerStopCancelsProviderAndLeavesTaskForRecoveryClassification()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rio-worker-stop-{Guid.NewGuid():N}", "state.db");
        var database = new SqliteDatabase(path);
        await database.InitializeAsync(CancellationToken.None);
        var repository = new SqliteTaskRepository(database);
        var provider = new CancellationAwareProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ollama:ModelReference"] = "test-model" })
            .Build();
        using var worker = new TaskWorker(repository, provider, configuration, NullLogger<TaskWorker>.Instance);

        try
        {
            await worker.StartAsync(CancellationToken.None);
            var submitted = await repository.CreateSubmissionAsync("stop-id", "stop worker test", CancellationToken.None);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await worker.StopAsync(CancellationToken.None);
            await provider.CancellationObserved.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var active = await repository.GetTaskAsync(submitted.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.Running, active?.State);
            await repository.RecoverAfterUncleanShutdownAsync(CancellationToken.None);
            var recovered = await repository.GetTaskAsync(submitted.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.Interrupted, recovered?.State);
            Assert.Null(recovered?.Result);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LateProviderResponseAfterPersistedCancellationCannotBecomeSuccess()
    {
        var path = Path.Combine(Path.GetTempPath(), $"rio-worker-{Guid.NewGuid():N}", "state.db");
        var database = new SqliteDatabase(path);
        await database.InitializeAsync(CancellationToken.None);
        var repository = new SqliteTaskRepository(database);
        var provider = new LateResponseProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Ollama:ModelReference"] = "test-model" })
            .Build();
        using var worker = new TaskWorker(repository, provider, configuration, NullLogger<TaskWorker>.Instance);

        try
        {
            await worker.StartAsync(CancellationToken.None);
            var submitted = await repository.CreateSubmissionAsync("late-response-id", "test cancellation", CancellationToken.None);
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var cancellation = await repository.RequestCancellationAsync(submitted.Task.TaskId, CancellationToken.None);
            Assert.Equal(TaskState.CancelRequested, cancellation?.State);

            provider.Release.TrySetResult(ModelGeneration.Success(
                """{"schemaVersion":1,"kind":"clarification","summary":"Late answer","questions":["Late?"]}"""));

            TaskDocument? final = null;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                final = await repository.GetTaskAsync(submitted.Task.TaskId, CancellationToken.None);
                if (final?.State == TaskState.Canceled)
                {
                    break;
                }

                await Task.Delay(20);
            }

            Assert.Equal(TaskState.Canceled, final?.State);
            Assert.Null(final?.Result);
        }
        finally
        {
            provider.Release.TrySetCanceled();
            await worker.StopAsync(CancellationToken.None);
            var directory = Path.GetDirectoryName(path)!;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private sealed class LateResponseProvider : IModelProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<ModelGeneration> Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Reachable));

        public async Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            // Deliberately ignores cancellation to simulate a provider returning late.
            return await Release.Task.ConfigureAwait(false);
        }
    }

    private sealed class CancellationAwareProvider : IModelProvider
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource CancellationObserved { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Reachable));

        public async Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                CancellationObserved.TrySetResult();
                throw;
            }

            return ModelGeneration.Failure("unexpected", "Provider wait ended unexpectedly.");
        }
    }
}
