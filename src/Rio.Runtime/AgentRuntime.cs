using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rio.Agent;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;

namespace Rio.Runtime;

/// <summary>
/// Optional agent-mode worker. It is registered only when <c>Agent:Enabled</c> is true, so
/// the Phase 1 reasoning path remains the default. It turns a submitted goal into a
/// validated action plan and executes it through the deterministic agent runtime.
/// </summary>
public sealed class AgentTaskWorker(
    ITaskRepository repository,
    IAgentPlanner planner,
    IAgentOrchestrator orchestrator,
    ILogger<AgentTaskWorker> logger,
    ExperienceRuntimeCoordinator? experience = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var task = await repository.TryClaimNextQueuedAsync(stoppingToken).ConfigureAwait(false);
                if (task is null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken).ConfigureAwait(false);
                    continue;
                }

                await ProcessAsync(task, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Agent task worker iteration failed: {ErrorType}", exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ProcessAsync(TaskDocument task, CancellationToken hostToken)
    {
        using var taskCancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        using var watcherCancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        var watcher = WatchCancellationAsync(task.TaskId, taskCancellation, watcherCancellation.Token);
        try
        {
            if (experience is not null)
            {
                await experience.MarkPendingAsync(task.TaskId, CancellationToken.None).ConfigureAwait(false);
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(ReasoningLimits.MaxTaskSeconds);
            var proposal = await planner.ProposeAsync(
                task.InputText, task.TaskId, deadline, taskCancellation.Token).ConfigureAwait(false);

            if (taskCancellation.IsCancellationRequested)
            {
                await CompleteTaskAsync(task.TaskId, TaskState.Canceled, null, null, hostToken)
                    .ConfigureAwait(false);
                return;
            }

            if (proposal.Plan is null)
            {
                await CompleteTaskAsync(task.TaskId, TaskState.Failed, null,
                    proposal.Error ?? new IpcError("model_output_invalid", "No valid action plan was produced."),
                    hostToken).ConfigureAwait(false);
                return;
            }

            var result = await orchestrator.ExecuteAsync(task.TaskId, proposal.Plan, taskCancellation.Token)
                .ConfigureAwait(false);
            var report = JsonSerializer.SerializeToElement(result.Report, ContractJson.Options);

            if (result.State == AgentRunState.Canceled)
            {
                // Keep the structured report so completed or verified steps are not erased by
                // a generic cancellation. Pre-action cancellation has no side effect to hide.
                await CompleteTaskAsync(task.TaskId, TaskState.Canceled, report, null, hostToken)
                    .ConfigureAwait(false);
                return;
            }

            await CompleteTaskAsync(
                task.TaskId,
                result.State == AgentRunState.Succeeded ? TaskState.Succeeded : TaskState.Failed,
                report,
                result.Error,
                hostToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
        {
            await CompleteTaskAsync(task.TaskId, TaskState.Canceled, null, null, hostToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested)
        {
            // Shutdown leaves the durable task nonterminal; startup recovery classifies it.
        }
        catch (Exception exception)
        {
            logger.LogError("Agent task {TaskId} failed: {ErrorType}", task.TaskId, exception.GetType().Name);
            await CompleteTaskAsync(task.TaskId, TaskState.Failed, null,
                new IpcError("internal_error", "Agent task processing failed."), hostToken).ConfigureAwait(false);
        }
        finally
        {
            watcherCancellation.Cancel();
            try
            {
                await watcher.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task CompleteTaskAsync(
        string taskId,
        TaskState terminalState,
        JsonElement? result,
        IpcError? error,
        CancellationToken hostToken)
    {
        var completed = await repository.CompleteAsync(
            taskId, terminalState, result, error, hostToken).ConfigureAwait(false);
        if (experience is not null)
        {
            await experience.RecordTerminalTaskAsync(completed, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task WatchCancellationAsync(
        string taskId,
        CancellationTokenSource taskCancellation,
        CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);
            var current = await repository.GetTaskAsync(taskId, token).ConfigureAwait(false);
            if (current is null || current.CancellationRequested || current.State == TaskState.CancelRequested)
            {
                taskCancellation.Cancel();
                return;
            }
        }
    }
}
