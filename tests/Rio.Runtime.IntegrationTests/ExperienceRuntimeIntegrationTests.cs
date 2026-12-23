using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Rio.Agent;
using Rio.Contracts;
using Rio.Core;
using Rio.Experience;
using Rio.Memory;
using Rio.Persistence;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

/// <summary>
/// Stage 3 runtime integration coverage. These tests use disposable SQLite databases, deterministic
/// clocks and identifiers, real runtime/store implementations, and narrow port doubles for agents,
/// providers and injected failures.
/// </summary>
[Trait("Layer", "1-DeterministicRuntime")]
public sealed class ExperienceRuntimeIntegrationTests
{
    private const string ScopeId = "local-user";
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AllTerminalOutcomesCreateExactlyOneExperienceWithAccurateTimestamps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();

        var succeeded = await CompleteTaskAsync(
            fixture, "outcome-succeeded", "Outcome succeeded objective marker.", TaskState.Succeeded);
        var (succeededExperience, succeededRecordedAt) = await RecordTaskAsync(fixture, succeeded.Task);
        AssertOutcome(
            succeededExperience, ExperienceOutcome.Succeeded, succeeded.StartedAt, succeeded.CompletedAt,
            succeededRecordedAt);

        var failed = await CompleteTaskAsync(
            fixture, "outcome-failed", "Outcome failed objective marker.", TaskState.Failed,
            error: new IpcError("provider_error", "DO_NOT_LEAK_RAW_FAILURE_MESSAGE"));
        var (failedExperience, failedRecordedAt) = await RecordTaskAsync(fixture, failed.Task);
        AssertOutcome(
            failedExperience, ExperienceOutcome.Failed, failed.StartedAt, failed.CompletedAt,
            failedRecordedAt);
        Assert.Equal("Task failed (provider_error).", failedExperience.OutcomeSummary);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(failedExperience), StringComparison.Ordinal);

        var canceled = await CompleteTaskAsync(
            fixture, "outcome-canceled", "Outcome canceled objective marker.", TaskState.Canceled);
        var (canceledExperience, canceledRecordedAt) = await RecordTaskAsync(fixture, canceled.Task);
        AssertOutcome(
            canceledExperience, ExperienceOutcome.Canceled, canceled.StartedAt, canceled.CompletedAt,
            canceledRecordedAt);
        Assert.Equal("Task was canceled before completion.", canceledExperience.OutcomeSummary);

        var interrupted = await CompleteTaskAsync(
            fixture, "outcome-interrupted", "Outcome interrupted objective marker.", TaskState.Failed,
            interrupt: true);
        Assert.Equal(TaskState.Interrupted, interrupted.Task.State);
        var (interruptedExperience, interruptedRecordedAt) = await RecordTaskAsync(fixture, interrupted.Task);
        AssertOutcome(
            interruptedExperience, ExperienceOutcome.Interrupted, interrupted.StartedAt,
            interrupted.CompletedAt, interruptedRecordedAt);
        Assert.Equal(
            "Task did not complete before interruption; automatic resume is disabled.",
            interruptedExperience.OutcomeSummary);

        var partial = await CompleteTaskAsync(
            fixture, "outcome-partial", "Outcome partial objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildReport(
                taskId, AgentRunState.Partial,
                [new AgentStepReport("step-verified", "test.capability", "DO_NOT_LEAK_DESCRIPTION",
                    "Verified", 1, null, null)],
                completed: ["step-verified"], failed: [], pending: [], awaitingApproval: []),
            error: new IpcError("partial_completion", "DO_NOT_LEAK_RAW_PARTIAL_ERROR"));
        var (partialExperience, partialRecordedAt) = await RecordTaskAsync(fixture, partial.Task);
        AssertOutcome(
            partialExperience, ExperienceOutcome.Partial, partial.StartedAt, partial.CompletedAt,
            partialRecordedAt);
        Assert.Equal(
            "Agent run partially completed; last verified step: step-verified. Remaining work is incomplete.",
            partialExperience.OutcomeSummary);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(partialExperience), StringComparison.Ordinal);

        foreach (var experience in new[]
                 {
                     succeededExperience, failedExperience, canceledExperience,
                     interruptedExperience, partialExperience
                 })
        {
            Assert.Equal(ScopeId, experience.ScopeId);
            Assert.Equal(ExperienceStatus.Active, experience.Status);
            Assert.Equal(ExperienceRetentionClass.Long, experience.RetentionClass);
            Assert.Equal(ExperienceSourceTrust.System, experience.SourceTrust);
            Assert.Equal(ExperiencePolicy.CurrentPolicyVersion, experience.PolicyVersion);
            Assert.Equal(50, experience.Importance);
            Assert.Equal(ExperiencePolicy.Hash(experience.Objective), experience.ObjectiveHash);
            Assert.Empty(experience.Decisions);
            Assert.Empty(experience.FollowUps);
            Assert.Null(experience.DecisionSummary);
        }

        Assert.Equal(5, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(5, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created';"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM ExperienceDecisions;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id IS NOT NULL;"));
    }

    [Fact]
    public async Task DuplicateCallbacksWithDifferentAttemptIdsReturnTheSameExperienceAndOneCreationEvent()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var completed = await CompleteTaskAsync(
            fixture, "retry-task", "Retry objective marker.", TaskState.Succeeded, markPending: true);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var first = await fixture.Coordinator.RecordTerminalTaskAsync(completed.Task, CancellationToken.None);
        Assert.NotNull(first);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await fixture.Coordinator.RecordTerminalTaskAsync(completed.Task, CancellationToken.None);
        Assert.NotNull(second);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = await fixture.Coordinator.RecordTerminalTaskAsync(completed.Task, CancellationToken.None);
        Assert.NotNull(third);

        Assert.Equal(first.ExperienceId, second.ExperienceId);
        Assert.Equal(first.ExperienceId, third.ExperienceId);
        Assert.Equal(first.CreatedUtc, second.CreatedUtc);
        Assert.Equal(first.CreatedUtc, third.CreatedUtc);
        Assert.Equal(first.TaskId, second.TaskId);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(1, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_attempt' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(2, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_retry' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));

        var retryDetails = await QueryStringsAsync(fixture,
            "SELECT details_json FROM AuditEvents WHERE event_type='experience.creation_retry' AND task_id=$task ORDER BY event_id;",
            ("$task", completed.Task.TaskId));
        Assert.Equal(2, retryDetails.Count);
        using var firstRetry = JsonDocument.Parse(retryDetails[0]);
        using var secondRetry = JsonDocument.Parse(retryDetails[1]);
        Assert.NotEqual(
            firstRetry.RootElement.GetProperty("attemptId").GetString(),
            secondRetry.RootElement.GetProperty("attemptId").GetString());
        Assert.DoesNotContain("Retry objective marker.", retryDetails[0], StringComparison.Ordinal);
        Assert.DoesNotContain("Retry objective marker.", retryDetails[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task IdenticalObjectivesRemainDistinctIndependentlyRetrievableExperiences()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        const string objective = "Identical objective marker.";

        var firstTask = await CompleteTaskAsync(
            fixture, "identical-1", objective, TaskState.Succeeded, markPending: true);
        var (first, _) = await RecordTaskAsync(fixture, firstTask.Task);
        var secondTask = await CompleteTaskAsync(
            fixture, "identical-2", objective, TaskState.Succeeded, markPending: true);
        var (second, _) = await RecordTaskAsync(fixture, secondTask.Task);

        Assert.NotEqual(first.TaskId, second.TaskId);
        Assert.NotEqual(first.ExperienceId, second.ExperienceId);
        Assert.Equal(objective, first.Objective);
        Assert.Equal(objective, second.Objective);
        Assert.Equal(ExperiencePolicy.Hash(objective), first.ObjectiveHash);
        Assert.Equal(first.ObjectiveHash, second.ObjectiveHash);

        Assert.Equal(first.ExperienceId,
            (await fixture.Store.FindByTaskAsync(first.TaskId, ScopeId, CancellationToken.None))!.ExperienceId);
        Assert.Equal(second.ExperienceId,
            (await fixture.Store.FindByTaskAsync(second.TaskId, ScopeId, CancellationToken.None))!.ExperienceId);
        var page = await fixture.Store.SearchAsync(
            new ExperienceQuery { ScopeId = ScopeId, Limit = 10 }, CancellationToken.None);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(
            new[] { first.TaskId, second.TaskId }.OrderBy(id => id, StringComparer.Ordinal),
            page.Items.Select(item => item.TaskId).OrderBy(id => id, StringComparer.Ordinal));
        var similar = await fixture.Store.FindSimilarAsync(
            first.ObjectiveHash, ScopeId, 10, CancellationToken.None);
        Assert.Equal(2, similar.Count);
        Assert.Equal(2, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
    }

    [Theory]
    [InlineData(AgentRunState.Succeeded, TaskState.Succeeded, ExperienceOutcome.Succeeded)]
    [InlineData(AgentRunState.Failed, TaskState.Failed, ExperienceOutcome.Failed)]
    [InlineData(AgentRunState.Canceled, TaskState.Canceled, ExperienceOutcome.Canceled)]
    [InlineData(AgentRunState.Partial, TaskState.Failed, ExperienceOutcome.Partial)]
    [InlineData(AgentRunState.OutcomeUnknown, TaskState.Failed, ExperienceOutcome.Failed)]
    public async Task AgentReportsMapToVerifiedExperienceOutcomesWithoutLeakingRawReportData(
        AgentRunState runState,
        TaskState expectedTaskState,
        ExperienceOutcome expectedOutcome)
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var steps = new List<AgentStepReport>();
        var completed = new List<string>();
        var failed = new List<string>();
        var pending = new List<string>();
        var awaitingApproval = new List<string>();
        switch (runState)
        {
            case AgentRunState.Succeeded:
                steps.Add(new AgentStepReport("step-verified", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Verified", 1, null, "DO_NOT_LEAK_VERIFICATION"));
                completed.Add("step-verified");
                break;
            case AgentRunState.Failed:
                steps.Add(new AgentStepReport("step-failed", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Failed", 1, "DO_NOT_LEAK_ERROR_CODE", null));
                failed.Add("step-failed");
                break;
            case AgentRunState.Canceled:
                steps.Add(new AgentStepReport("step-done", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Verified", 1, null, null));
                steps.Add(new AgentStepReport("step-pending", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Canceled", 0, null, null));
                completed.Add("step-done");
                pending.Add("step-pending");
                break;
            case AgentRunState.Partial:
                steps.Add(new AgentStepReport("step-done", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Verified", 1, null, null));
                steps.Add(new AgentStepReport("step-failed", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Failed", 1, "DO_NOT_LEAK_ERROR_CODE", null));
                steps.Add(new AgentStepReport("step-pending", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "Pending", 0, null, null));
                steps.Add(new AgentStepReport("step-approval", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "AwaitingApproval", 0, null, null));
                completed.Add("step-done");
                failed.Add("step-failed");
                pending.Add("step-pending");
                awaitingApproval.Add("step-approval");
                break;
            case AgentRunState.OutcomeUnknown:
                steps.Add(new AgentStepReport("step-uncertain", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "OutcomeUnknown", 1, "DO_NOT_LEAK_ERROR_CODE", null));
                failed.Add("step-uncertain");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(runState));
        }

        var error = runState switch
        {
            AgentRunState.Succeeded or AgentRunState.Canceled => null,
            AgentRunState.Partial => new IpcError("partial_completion", "DO_NOT_LEAK_RAW_ERROR"),
            AgentRunState.OutcomeUnknown => new IpcError("outcome_unknown", "DO_NOT_LEAK_RAW_ERROR"),
            _ => new IpcError("step_failed", "DO_NOT_LEAK_RAW_ERROR")
        };
        var orchestrator = new ScriptedOrchestrator(taskId => new AgentExecutionResult(
            new AgentExecutionReport(
                1, AgentExecutionReport.ReportKind, taskId, runState.ToString(), new string('b', 64),
                "DO_NOT_LEAK_REPORT_SUMMARY", steps, completed, failed, pending, awaitingApproval),
            error));
        var worker = new AgentTaskWorker(
            fixture.Repository, new ScriptedPlanner(), orchestrator,
            NullLogger<AgentTaskWorker>.Instance, fixture.Coordinator);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.SubmitText,
                    new SubmitTextRequest($"agent-{runState}", "Agent objective marker.")),
                CancellationToken.None);
            Assert.Equal("ok", response.Status);
            var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
            var experience = await WaitForExperienceAsync(fixture.Store, taskId, TimeSpan.FromSeconds(10));
            var task = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
            Assert.NotNull(task);
            Assert.Equal(expectedTaskState, task!.State);
            Assert.Equal(expectedOutcome, experience.Outcome);
            Assert.Equal(task.StartedUtc, experience.StartedUtc);
            Assert.NotNull(task.StartedUtc);
            Assert.Equal(task.UpdatedUtc, experience.CompletedUtc);
            Assert.Equal(
                expectedOutcome is ExperienceOutcome.Succeeded or ExperienceOutcome.Partial
                    ? task.UpdatedUtc
                    : null,
                experience.LastVerifiedUtc);
            Assert.Equal("Agent objective marker.", experience.Objective);
            Assert.Contains($"Agent report run state: {runState}.", experience.ExecutionSummary,
                StringComparison.Ordinal);
            Assert.DoesNotContain("DO_NOT_LEAK", Summaries(experience), StringComparison.Ordinal);
            Assert.DoesNotContain("DO_NOT_LEAK", experience.Objective, StringComparison.Ordinal);
            Assert.Null(experience.DecisionSummary);
            Assert.Empty(experience.Decisions);
            if (runState == AgentRunState.Partial)
            {
                Assert.Equal(3, experience.FollowUps.Count);
                Assert.Equal(
                    ["step-approval", "step-failed", "step-pending"],
                    experience.FollowUps.Select(followUp => followUp.SourceRef!)
                        .OrderBy(id => id, StringComparer.Ordinal));
                Assert.All(experience.FollowUps, followUp =>
                {
                    Assert.Equal(experience.ExperienceId, followUp.ExperienceId);
                    Assert.Equal(FollowUpSourceKind.Experience, followUp.SourceKind);
                    Assert.Equal(ScopeId, followUp.ScopeId);
                    Assert.Equal("unspecified", followUp.Priority);
                    Assert.Equal(FollowUpState.Open, followUp.State);
                    Assert.Null(followUp.DueUtc);
                    Assert.Null(followUp.DecidedBy);
                    Assert.Equal(experience.CreatedUtc, followUp.CreatedUtc);
                    Assert.Equal(experience.CreatedUtc, followUp.UpdatedUtc);
                    Assert.DoesNotContain("DO_NOT_LEAK", followUp.Text, StringComparison.Ordinal);
                });
                Assert.DoesNotContain(experience.FollowUps, followUp => followUp.SourceRef == "step-done");
            }
            else
            {
                Assert.Empty(experience.FollowUps);
            }

            switch (runState)
            {
                case AgentRunState.Succeeded:
                    Assert.Contains("Completed: step-verified.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Contains("Verified steps: 1.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Equal("Agent run succeeded.", experience.OutcomeSummary);
                    break;
                case AgentRunState.Failed:
                    Assert.Contains("Failed or unverified: step-failed.", experience.ExecutionSummary,
                        StringComparison.Ordinal);
                    Assert.Equal("Agent run failed.", experience.OutcomeSummary);
                    break;
                case AgentRunState.Canceled:
                    Assert.Contains("Completed: step-done.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Contains("Pending: step-pending.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Equal(
                        "Agent run was canceled; verified completed steps remain recorded.",
                        experience.OutcomeSummary);
                    break;
                case AgentRunState.Partial:
                    Assert.Contains("Completed: step-done.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Contains("Failed or unverified: step-failed.", experience.ExecutionSummary,
                        StringComparison.Ordinal);
                    Assert.Contains("Pending: step-pending.", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Contains("Awaiting approval: step-approval.", experience.ExecutionSummary,
                        StringComparison.Ordinal);
                    Assert.Contains("Last verified step: step-done.", experience.ExecutionSummary,
                        StringComparison.Ordinal);
                    Assert.Equal(
                        "Agent run partially completed; last verified step: step-done. Remaining work is incomplete.",
                        experience.OutcomeSummary);
                    Assert.Equal("Unfinished step failed: step-failed.",
                        Assert.Single(experience.FollowUps, followUp => followUp.SourceRef == "step-failed").Text);
                    Assert.Equal("Unfinished step is pending: step-pending.",
                        Assert.Single(experience.FollowUps, followUp => followUp.SourceRef == "step-pending").Text);
                    Assert.Equal("Unfinished step is awaiting approval: step-approval.",
                        Assert.Single(experience.FollowUps, followUp => followUp.SourceRef == "step-approval").Text);
                    break;
                case AgentRunState.OutcomeUnknown:
                    Assert.Contains("Failed or unverified: step-uncertain.", experience.ExecutionSummary,
                        StringComparison.Ordinal);
                    Assert.DoesNotContain("Completed:", experience.ExecutionSummary, StringComparison.Ordinal);
                    Assert.Equal(
                        "Agent run outcome is unknown; a side effect may have occurred and is not recorded as successful.",
                        experience.OutcomeSummary);
                    Assert.Null(experience.LastVerifiedUtc);
                    break;
            }

            Assert.Equal(1, await ScalarAsync(
                fixture,
                "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
                ("$task", taskId)));
            Assert.Equal(1, await ScalarAsync(
                fixture,
                "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
                ("$task", taskId)));
            Assert.Equal(0, await ScalarAsync(
                fixture, "SELECT COUNT(*) FROM ExperienceDecisions WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
            Assert.Equal(runState == AgentRunState.Partial ? 3 : 0, await ScalarAsync(
                fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
                ("$id", experience.ExperienceId)));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }
    }

    [Theory]
    [InlineData(AgentStepStatus.Pending, "Unfinished step is pending: step-unfinished.")]
    [InlineData(AgentStepStatus.Failed, "Unfinished step failed: step-unfinished.")]
    [InlineData(AgentStepStatus.AwaitingApproval, "Unfinished step is awaiting approval: step-unfinished.")]
    [InlineData(AgentStepStatus.VerificationFailed, "Unfinished step failed verification: step-unfinished.")]
    [InlineData(AgentStepStatus.Skipped, "Unfinished step was skipped: step-unfinished.")]
    public async Task PartialExperienceCreatesOpenFollowUpForUnfinishedStep(
        AgentStepStatus status,
        string expectedText)
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, $"partial-step-{status}", "Partial follow-up objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(taskId, ("step-unfinished", status)),
            error: new IpcError("partial_completion", "DO_NOT_LEAK_RAW_PARTIAL_ERROR"));

        var (experience, recordedAt) = await RecordTaskAsync(fixture, partial.Task);

        Assert.Equal(ExperienceOutcome.Partial, experience.Outcome);
        Assert.Equal(partial.CompletedAt, experience.LastVerifiedUtc);
        var followUp = Assert.Single(experience.FollowUps);
        Assert.Equal(experience.ExperienceId, followUp.ExperienceId);
        Assert.Equal(FollowUpSourceKind.Experience, followUp.SourceKind);
        Assert.Equal("step-unfinished", followUp.SourceRef);
        Assert.Equal(ScopeId, followUp.ScopeId);
        Assert.Equal(expectedText, followUp.Text);
        Assert.Null(followUp.DueUtc);
        Assert.Equal("unspecified", followUp.Priority);
        Assert.Equal(FollowUpState.Open, followUp.State);
        Assert.Null(followUp.DecidedBy);
        Assert.Equal(recordedAt, followUp.CreatedUtc);
        Assert.Equal(recordedAt, followUp.UpdatedUtc);
        Assert.DoesNotContain("DO_NOT_LEAK", followUp.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("completed", followUp.Text, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(1, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal("experience", await ScalarStringAsync(
            fixture, "SELECT source_kind FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Equal("step-unfinished", await ScalarStringAsync(
            fixture, "SELECT source_ref FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Equal(ScopeId, await ScalarStringAsync(
            fixture, "SELECT scope_id FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Equal(expectedText, await ScalarStringAsync(
            fixture, "SELECT text FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Equal("unspecified", await ScalarStringAsync(
            fixture, "SELECT priority FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Equal("open", await ScalarStringAsync(
            fixture, "SELECT state FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Null(await ScalarStringAsync(
            fixture, "SELECT due_utc FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));
        Assert.Null(await ScalarStringAsync(
            fixture, "SELECT decided_by FROM FollowUps WHERE follow_up_id=$id;",
            ("$id", followUp.FollowUpId)));

        var persisted = await fixture.Store.GetAsync(
            experience.ExperienceId, ScopeId, CancellationToken.None);
        Assert.NotNull(persisted);
        var reloaded = Assert.Single(persisted!.FollowUps);
        Assert.Equal(followUp.FollowUpId, reloaded.FollowUpId);
        Assert.Equal(expectedText, reloaded.Text);
        Assert.Equal("step-unfinished", reloaded.SourceRef);
        Assert.Equal(FollowUpState.Open, reloaded.State);
    }

    [Fact]
    public async Task PartialExperienceMixedStepsCreatesFollowUpsOnlyForUnfinishedWork()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, "partial-mixed-steps", "Partial mixed objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-verified", AgentStepStatus.Verified),
                ("step-succeeded", AgentStepStatus.Succeeded),
                ("step-pending", AgentStepStatus.Pending),
                ("step-failed", AgentStepStatus.Failed),
                ("step-verification-failed", AgentStepStatus.VerificationFailed),
                ("step-awaiting", AgentStepStatus.AwaitingApproval),
                ("step-skipped", AgentStepStatus.Skipped),
                ("step-unknown", AgentStepStatus.OutcomeUnknown),
                ("step-denied", AgentStepStatus.Denied),
                ("step-canceled", AgentStepStatus.Canceled)),
            error: new IpcError("partial_completion", "DO_NOT_LEAK_RAW_PARTIAL_ERROR"));

        var (experience, _) = await RecordTaskAsync(fixture, partial.Task);

        Assert.Equal(ExperienceOutcome.Partial, experience.Outcome);
        Assert.Equal(
            new[]
            {
                "step-awaiting", "step-failed", "step-pending", "step-skipped",
                "step-verification-failed"
            },
            experience.FollowUps.Select(followUp => followUp.SourceRef!)
                .OrderBy(id => id, StringComparer.Ordinal));
        Assert.Equal(
            new[]
            {
                "Unfinished step is awaiting approval: step-awaiting.",
                "Unfinished step failed: step-failed.",
                "Unfinished step is pending: step-pending.",
                "Unfinished step was skipped: step-skipped.",
                "Unfinished step failed verification: step-verification-failed."
            },
            experience.FollowUps.OrderBy(followUp => followUp.SourceRef, StringComparer.Ordinal)
                .Select(followUp => followUp.Text));
        Assert.All(experience.FollowUps, followUp =>
        {
            Assert.Equal(FollowUpSourceKind.Experience, followUp.SourceKind);
            Assert.Equal(ScopeId, followUp.ScopeId);
            Assert.Equal(FollowUpState.Open, followUp.State);
            Assert.Equal("unspecified", followUp.Priority);
            Assert.Null(followUp.DueUtc);
            Assert.Null(followUp.DecidedBy);
        });
        Assert.DoesNotContain(experience.FollowUps, followUp =>
            followUp.SourceRef is "step-verified" or "step-succeeded" or "step-unknown" or
                "step-denied" or "step-canceled");
        Assert.Contains("Completed: step-verified, step-succeeded.", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.Contains("Failed or unverified: step-failed, step-verification-failed, step-unknown, step-denied.",
            experience.ExecutionSummary, StringComparison.Ordinal);
        Assert.Contains("Pending: step-pending, step-skipped, step-canceled.", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.Contains("Awaiting approval: step-awaiting.", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Completed: step-unknown", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(experience), StringComparison.Ordinal);
        Assert.Equal(5, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
    }

    [Fact]
    public async Task PartialExperienceWithOnlyVerifiedOrSucceededStepsCreatesNoFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, "partial-completed-only", "Partial completed-only objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-verified", AgentStepStatus.Verified),
                ("step-succeeded", AgentStepStatus.Succeeded)));
        var (experience, _) = await RecordTaskAsync(fixture, partial.Task);

        Assert.Equal(ExperienceOutcome.Partial, experience.Outcome);
        Assert.Empty(experience.FollowUps);
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
    }

    [Fact]
    public async Task OutcomeUnknownStepIsNotTreatedAsCompletedOrUnfinishedFollowUp()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var steps = new List<AgentStepReport>
        {
            new("step-verified", "test.capability", "DO_NOT_LEAK_STEP_DESCRIPTION",
                nameof(AgentStepStatus.Verified), 1, null, "DO_NOT_LEAK_VERIFICATION"),
            new("step-unknown", "test.capability", "DO_NOT_LEAK_STEP_DESCRIPTION",
                nameof(AgentStepStatus.OutcomeUnknown), 1, "DO_NOT_LEAK_ERROR_CODE", null)
        };
        var unknown = await CompleteTaskAsync(
            fixture, "outcome-unknown-partial-report", "Outcome unknown objective marker.",
            TaskState.Failed,
            resultFactory: taskId => BuildReport(
                taskId, AgentRunState.OutcomeUnknown, steps,
                completed: ["step-verified"], failed: ["step-unknown"],
                pending: [], awaitingApproval: []),
            error: new IpcError("outcome_unknown", "DO_NOT_LEAK_RAW_ERROR"));

        var (experience, _) = await RecordTaskAsync(fixture, unknown.Task);

        Assert.Equal(ExperienceOutcome.Failed, experience.Outcome);
        Assert.Null(experience.LastVerifiedUtc);
        Assert.Empty(experience.FollowUps);
        Assert.Contains("Failed or unverified: step-unknown", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Completed: step-unknown", experience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.Contains("outcome is unknown", experience.OutcomeSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(experience), StringComparison.Ordinal);
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));

        var partialWithUnknown = await CompleteTaskAsync(
            fixture, "partial-with-unknown-step", "Partial unknown step objective marker.",
            TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-done", AgentStepStatus.Verified),
                ("step-unknown", AgentStepStatus.OutcomeUnknown),
                ("step-pending", AgentStepStatus.Pending)));
        var (partialExperience, _) = await RecordTaskAsync(fixture, partialWithUnknown.Task);

        Assert.Equal(ExperienceOutcome.Partial, partialExperience.Outcome);
        var followUp = Assert.Single(partialExperience.FollowUps);
        Assert.Equal("step-pending", followUp.SourceRef);
        Assert.DoesNotContain(partialExperience.FollowUps, item => item.SourceRef == "step-unknown");
        Assert.Contains("Failed or unverified: step-unknown", partialExperience.ExecutionSummary,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Completed: step-unknown", partialExperience.ExecutionSummary,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingOrMalformedReportsCreateNoInventedFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();

        var missing = await CompleteTaskAsync(
            fixture, "missing-report-followups", "Missing report objective marker.", TaskState.Failed);
        var (missingExperience, _) = await RecordTaskAsync(fixture, missing.Task);
        Assert.Equal(ExperienceOutcome.Failed, missingExperience.Outcome);
        Assert.Empty(missingExperience.FollowUps);

        var malformed = await CompleteTaskAsync(
            fixture, "malformed-report-followups", "Malformed report objective marker.",
            TaskState.Failed,
            resultFactory: taskId => BuildReport(
                taskId, (AgentRunState)999,
                [new AgentStepReport("step-missing", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", nameof(AgentStepStatus.Pending), 0, null, null)],
                completed: [], failed: [], pending: ["step-missing"], awaitingApproval: []),
            error: new IpcError("invalid_report", "DO_NOT_LEAK_RAW_ERROR"));
        var (malformedExperience, _) = await RecordTaskAsync(fixture, malformed.Task);
        Assert.Equal(ExperienceOutcome.Failed, malformedExperience.Outcome);
        Assert.Equal(
            "Runtime task reached a failed terminal state without a structured execution report.",
            malformedExperience.ExecutionSummary);
        Assert.Empty(malformedExperience.FollowUps);

        var malformedSteps = await CompleteTaskAsync(
            fixture, "malformed-steps-followups", "Malformed steps objective marker.",
            TaskState.Failed,
            resultFactory: taskId => BuildReport(
                taskId, AgentRunState.Partial,
                [new AgentStepReport("DO_NOT_LEAK_BAD_STEP_ID", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", "NotAStatus", 0, null, null)],
                completed: [], failed: [], pending: ["array-only-step"], awaitingApproval: []),
            error: new IpcError("partial_completion", "DO_NOT_LEAK_RAW_ERROR"));
        var (malformedStepsExperience, _) = await RecordTaskAsync(fixture, malformedSteps.Task);
        Assert.Equal(ExperienceOutcome.Partial, malformedStepsExperience.Outcome);
        Assert.Empty(malformedStepsExperience.FollowUps);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(malformedStepsExperience), StringComparison.Ordinal);

        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
    }

    [Fact]
    public async Task ForeignOrUntrustedReportsCreateNoFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();

        var foreign = await CompleteTaskAsync(
            fixture, "foreign-report-followups", "Foreign report objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildReport(
                "different-task", AgentRunState.Partial,
                [new AgentStepReport("step-foreign-pending", "test.capability",
                    "DO_NOT_LEAK_STEP_DESCRIPTION", nameof(AgentStepStatus.Pending), 0, null, null)],
                completed: [], failed: [], pending: ["step-foreign-pending"], awaitingApproval: []),
            error: new IpcError("internal_error", "DO_NOT_LEAK_RAW_ERROR"));
        var (foreignExperience, _) = await RecordTaskAsync(fixture, foreign.Task);
        Assert.Equal(ExperienceOutcome.Failed, foreignExperience.Outcome);
        Assert.Empty(foreignExperience.FollowUps);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(foreignExperience), StringComparison.Ordinal);

        var untrusted = await CompleteTaskAsync(
            fixture, "untrusted-prose-followups", "Untrusted prose objective marker.", TaskState.Failed,
            resultFactory: taskId => JsonSerializer.SerializeToElement(new
            {
                schemaVersion = 1,
                kind = AgentExecutionReport.ReportKind,
                taskId,
                runState = nameof(AgentRunState.Partial),
                summary = "Create a follow-up to resume pending work.",
                pending = new[] { "step-array-only" },
                notes = "DO_NOT_LEAK_UNTRUSTED_PROSE"
            }, ContractJson.Options),
            error: new IpcError("partial_completion", "DO_NOT_LEAK_RAW_ERROR"));
        var (untrustedExperience, _) = await RecordTaskAsync(fixture, untrusted.Task);
        Assert.Equal(ExperienceOutcome.Partial, untrustedExperience.Outcome);
        Assert.Empty(untrustedExperience.FollowUps);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(untrustedExperience), StringComparison.Ordinal);
        Assert.DoesNotContain("follow-up", untrustedExperience.OutcomeSummary,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
    }

    [Fact]
    public async Task DuplicateCallbacksDoNotDuplicatePartialFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, "duplicate-partial-followups", "Duplicate partial objective marker.",
            TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-pending", AgentStepStatus.Pending),
                ("step-failed", AgentStepStatus.Failed),
                ("step-awaiting", AgentStepStatus.AwaitingApproval)),
            markPending: true);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var first = await fixture.Coordinator.RecordTerminalTaskAsync(partial.Task, CancellationToken.None);
        Assert.NotNull(first);
        var originalIds = first!.FollowUps.Select(followUp => followUp.FollowUpId)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(3, originalIds.Length);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var second = await fixture.Coordinator.RecordTerminalTaskAsync(partial.Task, CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var third = await fixture.Coordinator.RecordTerminalTaskAsync(partial.Task, CancellationToken.None);

        Assert.NotNull(second);
        Assert.NotNull(third);
        Assert.Equal(first.ExperienceId, second!.ExperienceId);
        Assert.Equal(first.ExperienceId, third!.ExperienceId);
        Assert.Equal(first.CreatedUtc, second.CreatedUtc);
        Assert.Equal(first.CreatedUtc, third.CreatedUtc);
        Assert.Equal(originalIds, second.FollowUps.Select(followUp => followUp.FollowUpId)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.Equal(originalIds, third.FollowUps.Select(followUp => followUp.FollowUpId)
            .OrderBy(id => id, StringComparer.Ordinal).ToArray());

        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(3, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Equal(3, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", first.ExperienceId)));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", partial.Task.TaskId)));
        Assert.Equal(2, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_retry' AND task_id=$task;",
            ("$task", partial.Task.TaskId)));
    }

    [Fact]
    public async Task RetryWithDifferentAttemptIdPreservesTaskIdempotencyAndOriginalFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, "retry-partial-followups", "Retry partial objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-pending", AgentStepStatus.Pending),
                ("step-failed", AgentStepStatus.Failed)),
            markPending: true);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var first = await fixture.Coordinator.RecordTerminalTaskAsync(partial.Task, CancellationToken.None);
        Assert.NotNull(first);
        var originalFollowUps = first!.FollowUps.Select(followUp => (followUp.FollowUpId, followUp.Text))
            .OrderBy(item => item.FollowUpId, StringComparer.Ordinal).ToArray();

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var retry = await fixture.Coordinator.RecordTerminalTaskAsync(partial.Task, CancellationToken.None);
        Assert.NotNull(retry);

        Assert.Equal(first.ExperienceId, retry!.ExperienceId);
        Assert.Equal(first.CreatedUtc, retry.CreatedUtc);
        Assert.Equal(
            originalFollowUps,
            retry.FollowUps.Select(followUp => (followUp.FollowUpId, followUp.Text))
                .OrderBy(item => item.FollowUpId, StringComparer.Ordinal).ToArray());
        Assert.Equal(2, retry.FollowUps.Count);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(2, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", partial.Task.TaskId)));

        var attemptDetails = await QueryStringsAsync(fixture,
            "SELECT details_json FROM AuditEvents WHERE event_type='experience.creation_attempt' AND task_id=$task;",
            ("$task", partial.Task.TaskId));
        var retryDetails = await QueryStringsAsync(fixture,
            "SELECT details_json FROM AuditEvents WHERE event_type='experience.creation_retry' AND task_id=$task;",
            ("$task", partial.Task.TaskId));
        using var attemptDocument = JsonDocument.Parse(Assert.Single(attemptDetails));
        using var retryDocument = JsonDocument.Parse(Assert.Single(retryDetails));
        var attemptId = attemptDocument.RootElement.GetProperty("attemptId").GetString();
        var retryAttemptId = retryDocument.RootElement.GetProperty("attemptId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(attemptId));
        Assert.False(string.IsNullOrWhiteSpace(retryAttemptId));
        Assert.NotEqual(attemptId, retryAttemptId);
        Assert.DoesNotContain("Retry partial objective marker.", retryDetails[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeletingPartialExperienceRemovesOwnedFollowUpsAndKeepsDeletionBehaviorIntact()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var partial = await CompleteTaskAsync(
            fixture, "delete-partial-followups", "Delete partial objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-pending", AgentStepStatus.Pending),
                ("step-failed", AgentStepStatus.Failed)),
            markPending: true);
        var (experience, _) = await RecordTaskAsync(fixture, partial.Task);
        Assert.Equal(2, experience.FollowUps.Count);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var deleted = await fixture.Store.DeleteAsync(
            experience.ExperienceId, ScopeId, "delete-partial-op", "user_request", CancellationToken.None);

        Assert.False(deleted.AlreadyDeleted);
        Assert.Equal(experience.ExperienceId, deleted.ExperienceId);
        Assert.Equal(ScopeId, deleted.ScopeId);
        Assert.Equal(partial.Task.TaskId, deleted.TaskId);
        Assert.Equal(ExperienceOutcome.Partial, deleted.Outcome);
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM FollowUps WHERE experience_id=$id;",
            ("$id", experience.ExperienceId)));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Null(await fixture.Store.FindByTaskAsync(
            partial.Task.TaskId, ScopeId, CancellationToken.None));
        Assert.Equal("deleted", await ScalarStringAsync(
            fixture, "SELECT status FROM TaskExperiences WHERE task_id=$task;",
            ("$task", partial.Task.TaskId)));
        Assert.Equal(string.Empty, await ScalarStringAsync(
            fixture, "SELECT objective FROM TaskExperiences WHERE task_id=$task;",
            ("$task", partial.Task.TaskId)));
        var deletionDetails = await ScalarStringAsync(fixture,
            "SELECT details_json FROM AuditEvents WHERE event_type='experience.deleted' AND event_key=$key;",
            ("$key", "experience.delete:delete-partial-op"));
        Assert.NotNull(deletionDetails);
        using var deletionDocument = JsonDocument.Parse(deletionDetails!);
        Assert.Equal(2, deletionDocument.RootElement.GetProperty("followUpsDeleted").GetInt64());

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(await fixture.Coordinator.RecordTerminalTaskAsync(
            partial.Task, CancellationToken.None));
        Assert.Equal(0, await fixture.Coordinator.ReconcileAsync(CancellationToken.None));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.deleted';"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", partial.Task.TaskId)));
    }

    [Fact]
    public async Task DisabledRecordingCreatesNoPartialFollowUps()
    {
        await using var fixture = await RuntimeFixture.CreateAsync(enabled: false);
        var partial = await CompleteTaskAsync(
            fixture, "disabled-partial", "Disabled partial objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildPartialReport(
                taskId,
                ("step-pending", AgentStepStatus.Pending),
                ("step-failed", AgentStepStatus.Failed)));
        Assert.Equal(TaskState.Failed, partial.Task.State);

        Assert.Null(await fixture.Coordinator.RecordTerminalTaskAsync(
            partial.Task, CancellationToken.None));
        await fixture.Coordinator.InitializeAsync(CancellationToken.None);
        Assert.Null(await fixture.Coordinator.RecordTerminalTaskAsync(
            partial.Task.TaskId, CancellationToken.None));
        Assert.Equal(0, await fixture.Coordinator.ReconcileAsync(CancellationToken.None));

        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM MemoryScopes;"));
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type LIKE 'experience.%';"));
        var persistedTask = await fixture.Repository.GetTaskAsync(
            partial.Task.TaskId, CancellationToken.None);
        Assert.NotNull(persistedTask);
        Assert.Equal(TaskState.Failed, persistedTask!.State);
    }

    [Fact]
    public async Task WorkerFailureCreatesTaskLevelFailedExperienceWithoutRawProviderError()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var provider = new ScriptedModelProvider(() =>
            ModelGeneration.Failure("provider_error", "DO_NOT_LEAK_RAW_PROVIDER_ERROR"));
        var worker = new TaskWorker(
            fixture.Repository, provider, WorkerConfiguration(), NullLogger<TaskWorker>.Instance,
            fixture.Coordinator);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.SubmitText,
                    new SubmitTextRequest("worker-failure", "Worker failure objective marker.")),
                CancellationToken.None);
            Assert.Equal("ok", response.Status);
            var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
            var experience = await WaitForExperienceAsync(fixture.Store, taskId, TimeSpan.FromSeconds(10));
            var task = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
            Assert.NotNull(task);
            Assert.Equal(TaskState.Failed, task!.State);
            Assert.Equal("provider_error", task.Error?.Code);
            Assert.Equal("DO_NOT_LEAK_RAW_PROVIDER_ERROR", task.Error?.Message);
            Assert.Equal(ExperienceOutcome.Failed, experience.Outcome);
            Assert.Equal(
                "Runtime task reached a failed terminal state without a structured execution report.",
                experience.ExecutionSummary);
            Assert.Equal("Task failed (provider_error).", experience.OutcomeSummary);
            Assert.Null(experience.LastVerifiedUtc);
            Assert.DoesNotContain("DO_NOT_LEAK", Summaries(experience), StringComparison.Ordinal);
            Assert.Null(experience.DecisionSummary);
            Assert.Empty(experience.Decisions);
            Assert.Empty(experience.FollowUps);
            Assert.Equal(1, await ScalarAsync(
                fixture,
                "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
                ("$task", taskId)));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }
    }

    [Fact]
    public async Task MissingOrUntrustedAgentReportsStillCreateValidTaskLevelExperiences()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();

        var succeeded = await CompleteTaskAsync(
            fixture, "missing-report-succeeded", "Missing report succeeded marker.", TaskState.Succeeded);
        var (succeededExperience, _) = await RecordTaskAsync(fixture, succeeded.Task);
        Assert.Equal(ExperienceOutcome.Succeeded, succeededExperience.Outcome);
        Assert.Equal("Runtime task completed through the configured task worker.",
            succeededExperience.ExecutionSummary);
        Assert.Equal("Task succeeded.", succeededExperience.OutcomeSummary);
        Assert.Equal(succeeded.CompletedAt, succeededExperience.LastVerifiedUtc);

        var plan = await CompleteTaskAsync(
            fixture, "plan-proposal-result", "Plan proposal objective marker.", TaskState.Succeeded,
            resultFactory: _ => JsonSerializer.SerializeToElement(new
            {
                schemaVersion = 1,
                kind = "plan_proposal",
                summary = "DO_NOT_LEAK_PLAN_SUMMARY",
                steps = new[]
                {
                    new
                    {
                        stepId = "step-a",
                        description = "DO_NOT_LEAK_STEP_TEXT",
                        dependsOn = Array.Empty<string>(),
                        expectedOutcome = "DO_NOT_LEAK_EXPECTED"
                    },
                    new
                    {
                        stepId = "step-b",
                        description = "DO_NOT_LEAK_STEP_TEXT_2",
                        dependsOn = new[] { "step-a" },
                        expectedOutcome = "DO_NOT_LEAK_EXPECTED_2"
                    }
                }
            }, ContractJson.Options));
        var (planExperience, _) = await RecordTaskAsync(fixture, plan.Task);
        Assert.Equal(ExperienceOutcome.Succeeded, planExperience.Outcome);
        Assert.Equal(
            "Runtime task completed with a plan proposal containing 2 step(s).",
            planExperience.ExecutionSummary);
        Assert.Equal("Task succeeded with a plan proposal.", planExperience.OutcomeSummary);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(planExperience), StringComparison.Ordinal);

        var canceled = await CompleteTaskAsync(
            fixture, "missing-report-canceled", "Missing report canceled marker.", TaskState.Canceled);
        var (canceledExperience, _) = await RecordTaskAsync(fixture, canceled.Task);
        Assert.Equal(ExperienceOutcome.Canceled, canceledExperience.Outcome);
        Assert.Equal(
            "Runtime task was canceled before a structured completion report was recorded.",
            canceledExperience.ExecutionSummary);
        Assert.Null(canceledExperience.LastVerifiedUtc);

        var foreign = await CompleteTaskAsync(
            fixture, "foreign-report", "Foreign report objective marker.", TaskState.Failed,
            resultFactory: _ => JsonSerializer.SerializeToElement(new
            {
                schemaVersion = 1,
                kind = "agent_execution",
                taskId = "different-task",
                runState = "Succeeded",
                summary = "DO_NOT_LEAK_FOREIGN_REPORT",
                steps = Array.Empty<object>()
            }, ContractJson.Options),
            error: new IpcError("internal_error", "DO_NOT_LEAK_RAW_FAILURE"));
        var (foreignExperience, _) = await RecordTaskAsync(fixture, foreign.Task);
        Assert.Equal(ExperienceOutcome.Failed, foreignExperience.Outcome);
        Assert.Equal("Task failed (internal_error).", foreignExperience.OutcomeSummary);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(foreignExperience), StringComparison.Ordinal);

        var unsafeCode = await CompleteTaskAsync(
            fixture, "unsafe-error-code", "Unsafe error code objective marker.", TaskState.Failed,
            error: new IpcError("Unsafe Code Token=abc", "DO_NOT_LEAK_RAW_FAILURE"));
        var (unsafeExperience, _) = await RecordTaskAsync(fixture, unsafeCode.Task);
        Assert.Equal(ExperienceOutcome.Failed, unsafeExperience.Outcome);
        Assert.Equal("Task failed.", unsafeExperience.OutcomeSummary);
        Assert.DoesNotContain("Unsafe Code", Summaries(unsafeExperience), StringComparison.Ordinal);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(unsafeExperience), StringComparison.Ordinal);

        var malformed = await CompleteTaskAsync(
            fixture, "malformed-agent-report", "Malformed report objective marker.", TaskState.Failed,
            resultFactory: taskId => BuildReport(
                taskId, (AgentRunState)999,
                [new AgentStepReport("DO_NOT_LEAK_STEP_ID", "test.capability", "DO_NOT_LEAK_STEP_DESCRIPTION",
                    "NotAStatus", 0, "DO_NOT_LEAK_ERROR_CODE", null)],
                completed: ["DO_NOT_LEAK_COMPLETED_ID"], failed: [], pending: [], awaitingApproval: []),
            error: new IpcError("invalid_report", "DO_NOT_LEAK_RAW_FAILURE"));
        var (malformedExperience, _) = await RecordTaskAsync(fixture, malformed.Task);
        Assert.Equal(ExperienceOutcome.Failed, malformedExperience.Outcome);
        Assert.Equal(
            "Runtime task reached a failed terminal state without a structured execution report.",
            malformedExperience.ExecutionSummary);
        Assert.Equal("Task failed (invalid_report).", malformedExperience.OutcomeSummary);
        Assert.DoesNotContain("DO_NOT_LEAK", Summaries(malformedExperience), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedCreationWithoutPriorMarkerStillLeavesRetryableMarkerAndReconciles()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var flaky = new FlakyExperienceStore(fixture.Store);
        var failureLog = new RecordingLogger<ExperienceRuntimeCoordinator>();
        var coordinator = fixture.CreateCoordinator(flaky, failureLog);
        var completed = await CompleteTaskAsync(
            fixture, "no-marker-store-failure", "No marker failure objective marker.", TaskState.Succeeded);
        Assert.Equal(0, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var failedRecording = await coordinator.RecordTerminalTaskAsync(completed.Task, CancellationToken.None);
        Assert.Null(failedRecording);
        Assert.Equal(1, flaky.RecordCalls);
        Assert.Null(await fixture.Store.FindByTaskAsync(
            completed.Task.TaskId, ScopeId, CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        var task = await fixture.Repository.GetTaskAsync(completed.Task.TaskId, CancellationToken.None);
        Assert.NotNull(task);
        Assert.Equal(TaskState.Succeeded, task!.State);
        Assert.Null(task.Error);
        Assert.Contains(failureLog.Entries, entry =>
            entry.Level == LogLevel.Error &&
            entry.Message.Contains("Experience creation failed", StringComparison.Ordinal));

        flaky.FailRecord = false;
        var restarted = fixture.CreateCoordinator(flaky, new RecordingLogger<ExperienceRuntimeCoordinator>());
        Assert.Equal(1, await restarted.ReconcileAsync(CancellationToken.None));
        var experience = await fixture.Store.FindByTaskAsync(
            completed.Task.TaskId, ScopeId, CancellationToken.None);
        Assert.NotNull(experience);
        Assert.Equal(ExperienceOutcome.Succeeded, experience!.Outcome);
        Assert.Equal(completed.Task.StartedUtc, experience.StartedUtc);
        Assert.Equal(completed.Task.UpdatedUtc, experience.CompletedUtc);
        Assert.Equal(2, flaky.RecordCalls);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
    }

    [Fact]
    public async Task ExperienceStoreFailureKeepsTaskSucceededLogsErrorAndReconcilesAfterRestart()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        var flaky = new FlakyExperienceStore(fixture.Store);
        var failureLog = new RecordingLogger<ExperienceRuntimeCoordinator>();
        var coordinator = fixture.CreateCoordinator(flaky, failureLog);
        await coordinator.InitializeAsync(CancellationToken.None);
        var handler = new RuntimeRequestHandler(
            fixture.Repository, new ScriptedModelProvider(() => ModelGeneration.Failure("unused", "unused")),
            NullLogger<RuntimeRequestHandler>.Instance, fixture.Memory, new MemoryOptions(), coordinator);
        var worker = new TaskWorker(
            fixture.Repository, new ScriptedModelProvider(() => ModelGeneration.Success(ClarificationJson)),
            WorkerConfiguration(), NullLogger<TaskWorker>.Instance, coordinator);
        await worker.StartAsync(CancellationToken.None);
        string taskId;
        try
        {
            var response = await handler.HandleAsync(
                Request(Protocol.SubmitText,
                    new SubmitTextRequest("store-failure-task", "Store failure objective marker.")),
                CancellationToken.None);
            Assert.Equal("ok", response.Status);
            taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
            await WaitForLogAsync(failureLog, LogLevel.Error, "Experience creation failed",
                TimeSpan.FromSeconds(10));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }

        var failedTask = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.NotNull(failedTask);
        Assert.Equal(TaskState.Succeeded, failedTask!.State);
        Assert.Null(failedTask.Error);
        Assert.Equal("clarification", failedTask.Result?.GetProperty("kind").GetString());
        Assert.Equal(1, flaky.RecordCalls);
        Assert.Null(await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", taskId)));
        var failureEntry = Assert.Single(failureLog.Entries, entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("Experience creation failed", StringComparison.Ordinal));
        Assert.Contains(taskId, failureEntry.Message, StringComparison.Ordinal);
        Assert.Contains("IOException", failureEntry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Store failure objective marker.", failureEntry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("FLAKY_STORE_FAILURE", failureEntry.Message, StringComparison.Ordinal);

        flaky.FailRecord = false;
        var restartLog = new RecordingLogger<ExperienceRuntimeCoordinator>();
        var restarted = fixture.CreateCoordinator(fixture.Store, restartLog);
        var initialization = new RuntimeInitializationService(
            fixture.Database, fixture.Repository, NullLogger<RuntimeInitializationService>.Instance, restarted);
        await initialization.StartAsync(CancellationToken.None);

        var experience = await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None);
        Assert.NotNull(experience);
        Assert.Equal(ExperienceOutcome.Succeeded, experience!.Outcome);
        Assert.Equal(failedTask.StartedUtc, experience.StartedUtc);
        Assert.Equal(failedTask.UpdatedUtc, experience.CompletedUtc);
        Assert.Equal("Task succeeded with a clarification response.", experience.OutcomeSummary);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", taskId)));
        var afterRestart = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.Equal(TaskState.Succeeded, afterRestart!.State);
        Assert.Null(afterRestart.Error);
        Assert.Equal(0, await restarted.ReconcileAsync(CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
    }

    [Fact]
    public async Task QueuedCancellationIsMarkedAndRecordedIdempotentlyThroughTheRequestHandler()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var response = await fixture.Handler.HandleAsync(
            Request(Protocol.SubmitText,
                new SubmitTextRequest("queued-cancel-task", "Queued cancellation objective marker.")),
            CancellationToken.None);
        Assert.Equal("ok", response.Status);
        var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", taskId)));

        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        var canceled = await fixture.Handler.HandleAsync(
            Request(Protocol.CancelTask, new CancelTaskRequest(taskId)), CancellationToken.None);
        Assert.Equal("ok", canceled.Status);
        Assert.Equal("requested", canceled.Result!.Value.GetProperty("cancellation").GetString());
        var task = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.NotNull(task);
        Assert.Equal(TaskState.Canceled, task!.State);
        var experience = await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None);
        Assert.NotNull(experience);
        Assert.Equal(ExperienceOutcome.Canceled, experience!.Outcome);
        Assert.Null(experience.StartedUtc);
        Assert.Equal(task.UpdatedUtc, experience.CompletedUtc);
        Assert.Equal(fixture.Clock.UtcNow, experience.CreatedUtc);
        Assert.Null(experience.LastVerifiedUtc);
        Assert.Equal(
            "Runtime task was canceled before a structured completion report was recorded.",
            experience.ExecutionSummary);
        Assert.Equal("Task was canceled before completion.", experience.OutcomeSummary);

        var repeated = await fixture.Handler.HandleAsync(
            Request(Protocol.CancelTask, new CancelTaskRequest(taskId)), CancellationToken.None);
        Assert.Equal("ok", repeated.Status);
        Assert.Equal("already_terminal", repeated.Result!.Value.GetProperty("cancellation").GetString());
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", taskId)));
    }

    [Fact]
    public async Task RunningTaskCancellationThroughWorkerCreatesCanceledExperience()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var provider = new BlockingModelProvider();
        var worker = new TaskWorker(
            fixture.Repository, provider, WorkerConfiguration(), NullLogger<TaskWorker>.Instance,
            fixture.Coordinator);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.SubmitText,
                    new SubmitTextRequest("running-cancel-task", "Running cancellation objective marker.")),
                CancellationToken.None);
            Assert.Equal("ok", response.Status);
            var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
            await provider.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var running = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
            Assert.NotNull(running);
            Assert.Equal(TaskState.Running, running!.State);
            Assert.NotNull(running.StartedUtc);

            fixture.Clock.Advance(TimeSpan.FromMinutes(3));
            var canceled = await fixture.Handler.HandleAsync(
                Request(Protocol.CancelTask, new CancelTaskRequest(taskId)), CancellationToken.None);
            Assert.Equal("ok", canceled.Status);
            Assert.Equal("requested", canceled.Result!.Value.GetProperty("cancellation").GetString());

            var experience = await WaitForExperienceAsync(fixture.Store, taskId, TimeSpan.FromSeconds(10));
            var finalTask = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
            Assert.NotNull(finalTask);
            Assert.Equal(TaskState.Canceled, finalTask!.State);
            Assert.Equal(ExperienceOutcome.Canceled, experience.Outcome);
            Assert.Equal(running.StartedUtc, experience.StartedUtc);
            Assert.Equal(finalTask.UpdatedUtc, experience.CompletedUtc);
            Assert.Null(experience.LastVerifiedUtc);
            Assert.Equal(
                "Runtime task was canceled before a structured completion report was recorded.",
                experience.ExecutionSummary);
            Assert.Equal("Task was canceled before completion.", experience.OutcomeSummary);
            Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }
    }

    [Fact]
    public async Task DeletedExperienceIsNotRecreatedByRetryOrReconciliation()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var completed = await CompleteTaskAsync(
            fixture, "deleted-task", "Deleted experience objective marker.", TaskState.Succeeded,
            markPending: true);
        var (experience, _) = await RecordTaskAsync(fixture, completed.Task);
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var deleted = await fixture.Store.DeleteAsync(
            experience.ExperienceId, ScopeId, "delete-op-stage3", "user_request", CancellationToken.None);
        Assert.False(deleted.AlreadyDeleted);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var retry = await fixture.Coordinator.RecordTerminalTaskAsync(completed.Task.TaskId, CancellationToken.None);
        Assert.Null(retry);
        Assert.Contains(fixture.CoordinatorLog.Entries, entry =>
            entry.Level == LogLevel.Warning && entry.Message.Contains("deleted earlier", StringComparison.Ordinal));
        Assert.Equal(0, await fixture.Coordinator.ReconcileAsync(CancellationToken.None));

        Assert.Null(await fixture.Store.FindByTaskAsync(completed.Task.TaskId, ScopeId, CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal("deleted", await ScalarStringAsync(
            fixture, "SELECT status FROM TaskExperiences WHERE task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(string.Empty, await ScalarStringAsync(
            fixture, "SELECT objective FROM TaskExperiences WHERE task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_attempt' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        Assert.Equal(0, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_retry' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
    }

    [Fact]
    public async Task RetryWithChangedTaskObjectivePreservesOriginalExperienceAndAuditsMismatch()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var completed = await CompleteTaskAsync(
            fixture, "mismatch-task", "Original mismatch objective marker.", TaskState.Succeeded);
        var (original, _) = await RecordTaskAsync(fixture, completed.Task);

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var changed = completed.Task with { InputText = "Changed mismatch objective marker." };
        var retry = await fixture.Coordinator.RecordTerminalTaskAsync(changed, CancellationToken.None);
        Assert.NotNull(retry);
        Assert.Equal(original.ExperienceId, retry!.ExperienceId);
        Assert.Equal("Original mismatch objective marker.", retry.Objective);
        Assert.Equal(original.ObjectiveHash, retry.ObjectiveHash);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", completed.Task.TaskId)));
        var mismatchDetails = await QueryStringsAsync(fixture,
            "SELECT details_json FROM AuditEvents WHERE event_type='experience.identity_mismatch' AND task_id=$task;",
            ("$task", completed.Task.TaskId));
        var mismatch = Assert.Single(mismatchDetails);
        using var document = JsonDocument.Parse(mismatch);
        Assert.Equal(original.ObjectiveHash,
            document.RootElement.GetProperty("expectedObjectiveHash").GetString());
        Assert.Equal(ExperiencePolicy.Hash("Changed mismatch objective marker."),
            document.RootElement.GetProperty("observedObjectiveHash").GetString());
        Assert.DoesNotContain("Original mismatch objective marker.", mismatch, StringComparison.Ordinal);
        Assert.DoesNotContain("Changed mismatch objective marker.", mismatch, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupRecoveryMarksNonTerminalTaskInterruptedAndRecordsOneExperience()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        var submitted = await fixture.Repository.CreateSubmissionAsync(
            "interrupted-startup-task", "Interrupted startup objective marker.", CancellationToken.None);
        var taskId = submitted.Task.TaskId;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var claimed = await fixture.Repository.TryClaimNextQueuedAsync(CancellationToken.None);
        Assert.Equal(taskId, claimed?.TaskId);
        var startedAt = fixture.Clock.UtcNow;
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var recoveredAt = fixture.Clock.UtcNow;

        var initialization = new RuntimeInitializationService(
            fixture.Database, fixture.Repository, NullLogger<RuntimeInitializationService>.Instance,
            fixture.Coordinator);
        await initialization.StartAsync(CancellationToken.None);

        var task = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.NotNull(task);
        Assert.Equal(TaskState.Interrupted, task!.State);
        Assert.Equal(recoveredAt, task.UpdatedUtc);
        Assert.Null(task.Result);
        var experience = await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None);
        Assert.NotNull(experience);
        Assert.Equal(ExperienceOutcome.Interrupted, experience!.Outcome);
        Assert.Equal(startedAt, experience.StartedUtc);
        Assert.Equal(recoveredAt, experience.CompletedUtc);
        Assert.Equal(recoveredAt, experience.CreatedUtc);
        Assert.Null(experience.LastVerifiedUtc);
        Assert.Equal(
            "Task did not complete before interruption; automatic resume is disabled.",
            experience.OutcomeSummary);
        Assert.Empty(experience.Decisions);
        Assert.Empty(experience.FollowUps);
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", taskId)));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", taskId)));

        await initialization.StartAsync(CancellationToken.None);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", taskId)));
        Assert.Equal(0, await fixture.Coordinator.ReconcileAsync(CancellationToken.None));
        var stillInterrupted = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.Equal(TaskState.Interrupted, stillInterrupted!.State);
    }

    [Fact]
    public async Task StartupReconciliationRetriesTerminalTaskAfterCrashBeforeExperienceRecord()
    {
        await using var fixture = await RuntimeFixture.CreateAsync();
        await fixture.InitializeAsync();
        var response = await fixture.Handler.HandleAsync(
            Request(Protocol.SubmitText,
                new SubmitTextRequest("crash-terminal-task", "Crash terminal objective marker.")),
            CancellationToken.None);
        Assert.Equal("ok", response.Status);
        var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var claimed = await fixture.Repository.TryClaimNextQueuedAsync(CancellationToken.None);
        Assert.Equal(taskId, claimed?.TaskId);
        var startedAt = fixture.Clock.UtcNow;
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var completed = await fixture.Repository.CompleteAsync(
            taskId, TaskState.Succeeded, null, null, CancellationToken.None);
        Assert.Null(await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None));

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var restarted = fixture.CreateCoordinator(fixture.Store, new RecordingLogger<ExperienceRuntimeCoordinator>());
        var initialization = new RuntimeInitializationService(
            fixture.Database, fixture.Repository, NullLogger<RuntimeInitializationService>.Instance, restarted);
        await initialization.StartAsync(CancellationToken.None);

        var experience = await fixture.Store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None);
        Assert.NotNull(experience);
        Assert.Equal(ExperienceOutcome.Succeeded, experience!.Outcome);
        Assert.Equal(startedAt, experience.StartedUtc);
        Assert.Equal(completed.UpdatedUtc, experience.CompletedUtc);
        Assert.Equal(fixture.Clock.UtcNow, experience.CreatedUtc);
        Assert.Equal(completed.UpdatedUtc, experience.LastVerifiedUtc);
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(1, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.created' AND task_id=$task;",
            ("$task", taskId)));
        Assert.Equal(0, await restarted.ReconcileAsync(CancellationToken.None));
        Assert.Equal(1, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
    }

    [Fact]
    public async Task TerminalTaskCompletedBeforeEnablementIsNotAutomaticallyBackfilled()
    {
        await using var fixture = await RuntimeFixture.CreateAsync(enabled: false);
        var response = await fixture.Handler.HandleAsync(
            Request(Protocol.SubmitText,
                new SubmitTextRequest("pre-enable-task", "Pre-enablement objective marker.")),
            CancellationToken.None);
        Assert.Equal("ok", response.Status);
        var taskId = response.Result!.Value.GetProperty("taskId").GetString()!;
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var claimed = await fixture.Repository.TryClaimNextQueuedAsync(CancellationToken.None);
        Assert.Equal(taskId, claimed?.TaskId);
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        var completed = await fixture.Repository.CompleteAsync(
            taskId, TaskState.Succeeded, null, null, CancellationToken.None);
        Assert.Equal(TaskState.Succeeded, completed.State);
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM MemoryScopes;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type LIKE 'experience.%';"));

        var enabled = fixture.CreateCoordinator(
            fixture.Store, new RecordingLogger<ExperienceRuntimeCoordinator>(), enabled: true);
        var initialization = new RuntimeInitializationService(
            fixture.Database, fixture.Repository, NullLogger<RuntimeInitializationService>.Instance, enabled);
        await initialization.StartAsync(CancellationToken.None);

        Assert.Equal(1, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM MemoryScopes WHERE scope_id=$scope;", ("$scope", ScopeId)));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(0, await ScalarAsync(
            fixture,
            "SELECT COUNT(*) FROM AuditEvents WHERE event_type='experience.creation_pending' AND task_id=$task;",
            ("$task", taskId)));
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type LIKE 'experience.%';"));
        var task = await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None);
        Assert.Equal(TaskState.Succeeded, task!.State);
    }

    [Fact]
    public async Task DisabledRecordingPreservesExistingRuntimeBehaviorAndWritesNoDomainRows()
    {
        await using var fixture = await RuntimeFixture.CreateAsync(enabled: false);
        var provider = new ScriptedModelProvider(() => ModelGeneration.Success(ClarificationJson));
        var worker = new TaskWorker(
            fixture.Repository, provider, WorkerConfiguration(), NullLogger<TaskWorker>.Instance,
            fixture.Coordinator);
        await worker.StartAsync(CancellationToken.None);
        string succeededTaskId;
        try
        {
            var response = await fixture.Handler.HandleAsync(
                Request(Protocol.SubmitText,
                    new SubmitTextRequest("disabled-success", "Disabled success objective marker.")),
                CancellationToken.None);
            Assert.Equal("ok", response.Status);
            succeededTaskId = response.Result!.Value.GetProperty("taskId").GetString()!;
            var terminal = await WaitForTerminalAsync(
                fixture.Repository, succeededTaskId, TimeSpan.FromSeconds(10));
            Assert.Equal(TaskState.Succeeded, terminal.State);
            Assert.Equal("clarification", terminal.Result?.GetProperty("kind").GetString());
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
            worker.Dispose();
        }

        var queued = await fixture.Handler.HandleAsync(
            Request(Protocol.SubmitText,
                new SubmitTextRequest("disabled-cancel", "Disabled cancel objective marker.")),
            CancellationToken.None);
        Assert.Equal("ok", queued.Status);
        var canceledTaskId = queued.Result!.Value.GetProperty("taskId").GetString()!;
        var canceled = await fixture.Handler.HandleAsync(
            Request(Protocol.CancelTask, new CancelTaskRequest(canceledTaskId)), CancellationToken.None);
        Assert.Equal("ok", canceled.Status);
        Assert.Equal("requested", canceled.Result!.Value.GetProperty("cancellation").GetString());
        var canceledTask = await fixture.Repository.GetTaskAsync(canceledTaskId, CancellationToken.None);
        Assert.Equal(TaskState.Canceled, canceledTask!.State);

        await fixture.Coordinator.InitializeAsync(CancellationToken.None);
        Assert.Null(await fixture.Coordinator.RecordTerminalTaskAsync(canceledTask, CancellationToken.None));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM MemoryScopes;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM TaskExperiences;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM ExperienceDecisions;"));
        Assert.Equal(0, await ScalarAsync(fixture, "SELECT COUNT(*) FROM FollowUps;"));
        Assert.Equal(0, await ScalarAsync(
            fixture, "SELECT COUNT(*) FROM AuditEvents WHERE event_type LIKE 'experience.%';"));

        var get = await fixture.Handler.HandleAsync(
            Request(Protocol.GetTask, new GetTaskRequest(succeededTaskId)), CancellationToken.None);
        Assert.Equal("ok", get.Status);
        Assert.Equal("succeeded", get.Result!.Value.GetProperty("taskState").GetString());
        Assert.Equal("clarification", get.Result.Value.GetProperty("result").GetProperty("kind").GetString());
    }

    [Fact]
    public void CompositionRootRegistersExperienceServicesAndValidatesConfiguration()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rio-experience-composition-{Guid.NewGuid():N}");
        try
        {
            var database = new SqliteDatabase(Path.Combine(directory, "state.db"));
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Experience:Enabled"] = "true",
                    ["Experience:ScopeId"] = ScopeId
                })
                .Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(database);
            services.AddSingleton<IClock>(new FixedClock(BaseTime));
            services.AddSingleton<IIdGenerator>(new IncrementingIdGenerator("composition"));
            services.AddSingleton<IMemoryStore>(provider => new SqliteMemoryStore(
                database, provider.GetRequiredService<IClock>(),
                provider.GetRequiredService<IIdGenerator>(), new MemoryOptions()));
            services.AddSingleton<ITaskRepository>(provider => new SqliteTaskRepository(
                database, provider.GetRequiredService<IClock>()));
            var options = services.AddRioExperience(configuration);
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateOnBuild = true,
                ValidateScopes = true
            });

            Assert.True(options.Enabled);
            Assert.Equal(ScopeId, options.ScopeId);
            Assert.True(provider.GetRequiredService<ExperienceRuntimeCoordinator>().IsEnabled);
            Assert.IsType<SqliteExperienceStore>(provider.GetRequiredService<IExperienceStore>());
            Assert.IsType<SqliteExperienceLifecycleJournal>(
                provider.GetRequiredService<IExperienceLifecycleJournal>());

            var disabledOptions = new ServiceCollection()
                .AddRioExperience(new ConfigurationBuilder().Build());
            Assert.False(disabledOptions.Enabled);
            Assert.Equal(string.Empty, disabledOptions.ScopeId);

            var invalidConfiguration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Experience:Enabled"] = "true",
                    ["Experience:ScopeId"] = string.Empty
                })
                .Build();
            Assert.Throws<ExperienceValidationException>(() =>
                new ServiceCollection().AddRioExperience(invalidConfiguration));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void AgentAndExperienceAssembliesKeepApprovedDependencyDirection()
    {
        var agentReferences = typeof(AgentOrchestrator).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();
        Assert.DoesNotContain("Rio.Experience", agentReferences);
        Assert.DoesNotContain("Rio.Persistence", agentReferences);
        Assert.DoesNotContain(agentReferences,
            name => name.Contains("Sqlite", StringComparison.OrdinalIgnoreCase));

        var experienceReferences = typeof(ExperiencePolicy).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();
        Assert.DoesNotContain("Rio.Persistence", experienceReferences);
        Assert.DoesNotContain("Rio.Agent", experienceReferences);
        Assert.DoesNotContain("Microsoft.Data.Sqlite", experienceReferences);

        var runtimeReferences = typeof(ExperienceRuntimeCoordinator).Assembly.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .ToArray();
        Assert.Contains("Rio.Experience", runtimeReferences);
    }

    private static async Task<(TaskDocument Task, DateTimeOffset StartedAt, DateTimeOffset CompletedAt)>
        CompleteTaskAsync(
            RuntimeFixture fixture,
            string submissionId,
            string objective,
            TaskState terminalState,
            JsonElement? result = null,
            Func<string, JsonElement?>? resultFactory = null,
            IpcError? error = null,
            bool interrupt = false,
            bool markPending = false)
    {
        var submitted = await fixture.Repository.CreateSubmissionAsync(
            submissionId, objective, CancellationToken.None);
        var taskId = submitted.Task.TaskId;
        if (markPending)
        {
            await fixture.Coordinator.MarkPendingAsync(taskId, CancellationToken.None);
        }

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var claimed = await fixture.Repository.TryClaimNextQueuedAsync(CancellationToken.None);
        Assert.NotNull(claimed);
        Assert.Equal(taskId, claimed!.TaskId);
        var startedAt = fixture.Clock.UtcNow;
        fixture.Clock.Advance(TimeSpan.FromMinutes(2));
        TaskDocument completed;
        if (interrupt)
        {
            await fixture.Repository.RecoverAfterUncleanShutdownAsync(CancellationToken.None);
            completed = (await fixture.Repository.GetTaskAsync(taskId, CancellationToken.None))!;
        }
        else
        {
            completed = await fixture.Repository.CompleteAsync(
                taskId, terminalState, resultFactory is null ? result : resultFactory(taskId), error,
                CancellationToken.None);
        }

        var completedAt = fixture.Clock.UtcNow;
        return (completed, startedAt, completedAt);
    }

    private static async Task<(TaskExperience Experience, DateTimeOffset RecordedAt)> RecordTaskAsync(
        RuntimeFixture fixture,
        TaskDocument task)
    {
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var recordedAt = fixture.Clock.UtcNow;
        var experience = await fixture.Coordinator.RecordTerminalTaskAsync(task, CancellationToken.None);
        Assert.NotNull(experience);
        return (experience!, recordedAt);
    }

    private static void AssertOutcome(
        TaskExperience experience,
        ExperienceOutcome expectedOutcome,
        DateTimeOffset startedAt,
        DateTimeOffset completedAt,
        DateTimeOffset recordedAt)
    {
        Assert.Equal(expectedOutcome, experience.Outcome);
        Assert.Equal(startedAt, experience.StartedUtc);
        Assert.Equal(completedAt, experience.CompletedUtc);
        Assert.Equal(recordedAt, experience.CreatedUtc);
        Assert.Equal(
            expectedOutcome is ExperienceOutcome.Succeeded or ExperienceOutcome.Partial
                ? completedAt
                : null,
            experience.LastVerifiedUtc);
    }

    private static string Summaries(TaskExperience experience) =>
        $"{experience.ExecutionSummary} {experience.OutcomeSummary} {experience.DecisionSummary}";

    private static JsonElement BuildReport(
        string taskId,
        AgentRunState runState,
        List<AgentStepReport> steps,
        List<string> completed,
        List<string> failed,
        List<string> pending,
        List<string> awaitingApproval) =>
        JsonSerializer.SerializeToElement(new AgentExecutionReport(
            1, AgentExecutionReport.ReportKind, taskId, runState.ToString(), new string('b', 64),
            "DO_NOT_LEAK_REPORT_SUMMARY", steps, completed, failed, pending, awaitingApproval),
            ContractJson.Options);

    private static JsonElement BuildPartialReport(
        string taskId,
        params (string StepId, AgentStepStatus Status)[] steps)
    {
        var stepReports = new List<AgentStepReport>();
        var completed = new List<string>();
        var failed = new List<string>();
        var pending = new List<string>();
        var awaitingApproval = new List<string>();
        foreach (var (stepId, status) in steps)
        {
            stepReports.Add(new AgentStepReport(
                stepId,
                "test.capability",
                "DO_NOT_LEAK_STEP_DESCRIPTION",
                status.ToString(),
                1,
                status is AgentStepStatus.Failed or AgentStepStatus.VerificationFailed or
                    AgentStepStatus.Denied or AgentStepStatus.OutcomeUnknown
                    ? "DO_NOT_LEAK_ERROR_CODE"
                    : null,
                status is AgentStepStatus.Verified or AgentStepStatus.Succeeded
                    ? "DO_NOT_LEAK_VERIFICATION"
                    : null));
            switch (status)
            {
                case AgentStepStatus.Succeeded or AgentStepStatus.Verified:
                    completed.Add(stepId);
                    break;
                case AgentStepStatus.Failed or AgentStepStatus.VerificationFailed or
                    AgentStepStatus.Denied or AgentStepStatus.OutcomeUnknown:
                    failed.Add(stepId);
                    break;
                case AgentStepStatus.Pending or AgentStepStatus.Running or
                    AgentStepStatus.Skipped or AgentStepStatus.Canceled:
                    pending.Add(stepId);
                    break;
                case AgentStepStatus.AwaitingApproval:
                    awaitingApproval.Add(stepId);
                    break;
            }
        }

        return BuildReport(taskId, AgentRunState.Partial, stepReports, completed, failed, pending,
            awaitingApproval);
    }

    private static IConfiguration WorkerConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Ollama:ModelReference"] = "test-model"
            })
            .Build();

    private static IpcRequestEnvelope Request<T>(string operation, T payload) =>
        new(Protocol.Version, Guid.NewGuid().ToString("N"), operation,
            JsonSerializer.SerializeToElement(payload, ContractJson.Options),
            DateTimeOffset.UtcNow.AddSeconds(5));

    private static async Task<TaskExperience> WaitForExperienceAsync(
        IExperienceStore store,
        string taskId,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            var experience = await store.FindByTaskAsync(taskId, ScopeId, CancellationToken.None);
            if (experience is not null)
            {
                return experience;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Experience was not recorded within the test timeout.");
    }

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

            await Task.Delay(25);
        }

        throw new TimeoutException("Task did not reach a terminal state within the test timeout.");
    }

    private static async Task WaitForLogAsync(
        RecordingLogger<ExperienceRuntimeCoordinator> logger,
        LogLevel level,
        string messageFragment,
        TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (logger.Entries.Any(entry =>
                    entry.Level == level &&
                    entry.Message.Contains(messageFragment, StringComparison.Ordinal)))
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException("Expected log entry was not observed within the test timeout.");
    }

    private static async Task<long> ScalarAsync(
        RuntimeFixture fixture,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = Open(fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task<string?> ScalarStringAsync(
        RuntimeFixture fixture,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = Open(fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture);
    }

    private static async Task<List<string>> QueryStringsAsync(
        RuntimeFixture fixture,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var connection = Open(fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var parameter in parameters)
        {
            command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        }

        var results = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            results.Add(reader.GetString(0));
        }

        return results;
    }

    private static SqliteConnection Open(string databasePath) =>
        new(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());

    private const string ClarificationJson =
        """{"schemaVersion":1,"kind":"clarification","summary":"Need detail","questions":["Which?"]}""";

    private sealed class MutableClock(DateTimeOffset initial) : IClock
    {
        private readonly object _sync = new();
        private DateTimeOffset _now = initial;

        public DateTimeOffset UtcNow
        {
            get
            {
                lock (_sync)
                {
                    return _now;
                }
            }
            set
            {
                lock (_sync)
                {
                    _now = value;
                }
            }
        }

        public void Advance(TimeSpan by)
        {
            lock (_sync)
            {
                _now = _now.Add(by);
            }
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        private readonly object _sync = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_sync)
                {
                    return _entries.ToArray();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_sync)
            {
                _entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class RuntimeFixture : IAsyncDisposable
    {
        private RuntimeFixture(
            string directory,
            string databasePath,
            SqliteDatabase database,
            MutableClock clock,
            IncrementingIdGenerator ids,
            SqliteMemoryStore memory,
            SqliteTaskRepository repository,
            SqliteExperienceStore store,
            SqliteExperienceLifecycleJournal journal,
            ExperienceRuntimeOptions options,
            RecordingLogger<ExperienceRuntimeCoordinator> coordinatorLog,
            ExperienceRuntimeCoordinator coordinator,
            RuntimeRequestHandler handler)
        {
            Directory = directory;
            DatabasePath = databasePath;
            Database = database;
            Clock = clock;
            Ids = ids;
            Memory = memory;
            Repository = repository;
            Store = store;
            Journal = journal;
            Options = options;
            CoordinatorLog = coordinatorLog;
            Coordinator = coordinator;
            Handler = handler;
        }

        public string Directory { get; }

        public string DatabasePath { get; }

        public SqliteDatabase Database { get; }

        public MutableClock Clock { get; }

        public IncrementingIdGenerator Ids { get; }

        public SqliteMemoryStore Memory { get; }

        public SqliteTaskRepository Repository { get; }

        public SqliteExperienceStore Store { get; }

        public SqliteExperienceLifecycleJournal Journal { get; }

        public ExperienceRuntimeOptions Options { get; }

        public RecordingLogger<ExperienceRuntimeCoordinator> CoordinatorLog { get; }

        public ExperienceRuntimeCoordinator Coordinator { get; }

        public RuntimeRequestHandler Handler { get; }

        public static async Task<RuntimeFixture> CreateAsync(
            bool enabled = true,
            string scopeId = ScopeId)
        {
            var directory = Path.Combine(
                Path.GetTempPath(), $"rio-experience-runtime-{Guid.NewGuid():N}");
            var databasePath = Path.Combine(directory, "state.db");
            var database = new SqliteDatabase(databasePath);
            await database.InitializeAsync(CancellationToken.None);
            var clock = new MutableClock(BaseTime);
            var ids = new IncrementingIdGenerator("exp");
            var memoryOptions = new MemoryOptions
            {
                Enabled = false,
                ExportRoot = Path.Combine(directory, "exports")
            };
            var memory = new SqliteMemoryStore(database, clock, ids, memoryOptions);
            var repository = new SqliteTaskRepository(database, clock);
            var store = new SqliteExperienceStore(database, clock, ids);
            var journal = new SqliteExperienceLifecycleJournal(database);
            var options = new ExperienceRuntimeOptions { Enabled = enabled, ScopeId = scopeId };
            var coordinatorLog = new RecordingLogger<ExperienceRuntimeCoordinator>();
            var coordinator = new ExperienceRuntimeCoordinator(
                repository, store, journal, memory, clock, ids, options, coordinatorLog);
            var handler = new RuntimeRequestHandler(
                repository, new ScriptedModelProvider(() => ModelGeneration.Failure("unused", "unused")),
                NullLogger<RuntimeRequestHandler>.Instance, memory, memoryOptions, coordinator);
            return new RuntimeFixture(
                directory, databasePath, database, clock, ids, memory, repository, store, journal,
                options, coordinatorLog, coordinator, handler);
        }

        public ExperienceRuntimeCoordinator CreateCoordinator(
            IExperienceStore store,
            RecordingLogger<ExperienceRuntimeCoordinator>? logger = null,
            bool? enabled = null)
        {
            var options = new ExperienceRuntimeOptions
            {
                Enabled = enabled ?? Options.Enabled,
                ScopeId = Options.ScopeId
            };
            return new ExperienceRuntimeCoordinator(
                Repository, store, Journal, Memory, Clock, Ids, options,
                logger ?? new RecordingLogger<ExperienceRuntimeCoordinator>());
        }

        public Task InitializeAsync() => Coordinator.InitializeAsync(CancellationToken.None);

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class ScriptedModelProvider(Func<ModelGeneration> generate) : IModelProvider
    {
        public int GenerateCalls { get; private set; }

        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

        public Task<ModelGeneration> GenerateAsync(
            ModelRequest request,
            CancellationToken cancellationToken)
        {
            GenerateCalls++;
            return Task.FromResult(generate());
        }
    }

    private sealed class BlockingModelProvider : IModelProvider
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Reachable));

        public async Task<ModelGeneration> GenerateAsync(
            ModelRequest request,
            CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ModelGeneration.Failure("unexpected", "Provider wait ended unexpectedly.");
        }
    }

    private sealed class ScriptedPlanner : IAgentPlanner
    {
        public Task<AgentPlanProposalResult> ProposeAsync(
            string goal,
            string requestId,
            DateTimeOffset taskDeadlineUtc,
            CancellationToken cancellationToken)
        {
            var step = new AgentPlanStep(
                "step-verified", "test.capability", JsonSerializer.SerializeToElement(new { }),
                "DO_NOT_LEAK_STEP_DESCRIPTION", [], "DO_NOT_LEAK_EXPECTED");
            return Task.FromResult(new AgentPlanProposalResult(
                new AgentPlan("DO_NOT_LEAK_PLAN_SUMMARY", [step]), null, 1));
        }
    }

    private sealed class ScriptedOrchestrator(Func<string, AgentExecutionResult> factory) : IAgentOrchestrator
    {
        public Task<AgentExecutionResult> ExecuteAsync(
            string taskId,
            AgentPlan plan,
            CancellationToken cancellationToken) =>
            Task.FromResult(factory(taskId));
    }

    private sealed class FlakyExperienceStore(IExperienceStore inner) : IExperienceStore
    {
        public bool FailRecord { get; set; } = true;

        public int RecordCalls { get; private set; }

        public Task<TaskExperience> RecordAsync(
            ExperienceDraft draft,
            CancellationToken cancellationToken)
        {
            RecordCalls++;
            if (FailRecord)
            {
                throw new IOException("FLAKY_STORE_FAILURE DO_NOT_LEAK");
            }

            return inner.RecordAsync(draft, cancellationToken);
        }

        public Task<TaskExperience?> FindByTaskAsync(
            string taskId,
            string scopeId,
            CancellationToken cancellationToken) =>
            inner.FindByTaskAsync(taskId, scopeId, cancellationToken);

        public Task<TaskExperience?> GetAsync(
            string experienceId,
            string scopeId,
            CancellationToken cancellationToken) =>
            inner.GetAsync(experienceId, scopeId, cancellationToken);

        public Task<IReadOnlyList<TaskExperience>> FindSimilarAsync(
            string objectiveHash,
            string scopeId,
            int limit,
            CancellationToken cancellationToken) =>
            inner.FindSimilarAsync(objectiveHash, scopeId, limit, cancellationToken);

        public Task<ExperienceDecision> AddDecisionAsync(
            string experienceId,
            string scopeId,
            DecisionDraft draft,
            CancellationToken cancellationToken) =>
            inner.AddDecisionAsync(experienceId, scopeId, draft, cancellationToken);

        public Task<FollowUp> AddFollowUpAsync(
            string experienceId,
            string scopeId,
            FollowUpDraft draft,
            CancellationToken cancellationToken) =>
            inner.AddFollowUpAsync(experienceId, scopeId, draft, cancellationToken);

        public Task<ExperiencePage> SearchAsync(
            ExperienceQuery query,
            CancellationToken cancellationToken) =>
            inner.SearchAsync(query, cancellationToken);

        public Task<ExperiencePage> SearchBoundedAsync(
            ExperienceQuery query,
            PageItemSelector<ExperienceHit> selectCount,
            CancellationToken cancellationToken) =>
            inner.SearchBoundedAsync(query, selectCount, cancellationToken);

        public Task<TaskExperience?> GetBaseAsync(
            string experienceId,
            string scopeId,
            CancellationToken cancellationToken) =>
            inner.GetBaseAsync(experienceId, scopeId, cancellationToken);

        public Task<ExperienceDecisionPage> GetDecisionPageAsync(
            string experienceId,
            string scopeId,
            int limit,
            string? continuationToken,
            PageItemSelector<ExperienceDecision> selectCount,
            CancellationToken cancellationToken) =>
            inner.GetDecisionPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);

        public Task<ExperienceFollowUpPage> GetFollowUpPageAsync(
            string experienceId,
            string scopeId,
            int limit,
            string? continuationToken,
            PageItemSelector<FollowUp> selectCount,
            CancellationToken cancellationToken) =>
            inner.GetFollowUpPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);

        public Task<ExperienceEntityLinkPage> GetEntityLinkPageAsync(
            string experienceId,
            string scopeId,
            int limit,
            string? continuationToken,
            PageItemSelector<ExperienceEntityLink> selectCount,
            CancellationToken cancellationToken) =>
            inner.GetEntityLinkPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);

        public Task<ExperienceArtifactLinkPage> GetArtifactLinkPageAsync(
            string experienceId,
            string scopeId,
            int limit,
            string? continuationToken,
            PageItemSelector<ExperienceArtifactLink> selectCount,
            CancellationToken cancellationToken) =>
            inner.GetArtifactLinkPageAsync(experienceId, scopeId, limit, continuationToken,
                selectCount, cancellationToken);

        public Task<FollowUpPage> ListFollowUpsAsync(
            FollowUpQuery query,
            PageItemSelector<FollowUp> selectCount,
            CancellationToken cancellationToken) =>
            inner.ListFollowUpsAsync(query, selectCount, cancellationToken);

        public Task<ExperienceCorrectionResult> CorrectAsync(
            string experienceId,
            string scopeId,
            string operationId,
            string expectedContentHash,
            string reasonCode,
            string? executionSummary,
            string? outcomeSummary,
            string? decisionSummary,
            CancellationToken cancellationToken) =>
            inner.CorrectAsync(experienceId, scopeId, operationId, expectedContentHash,
                reasonCode, executionSummary, outcomeSummary, decisionSummary, cancellationToken);

        public Task<FollowUp> UpdateFollowUpAsync(
            string scopeId,
            string followUpId,
            string operationId,
            string expectedVersion,
            string reasonCode,
            string text,
            DateTimeOffset? dueUtc,
            string priority,
            FollowUpState state,
            CancellationToken cancellationToken) =>
            inner.UpdateFollowUpAsync(scopeId, followUpId, operationId, expectedVersion,
                reasonCode, text, dueUtc, priority, state, cancellationToken);

        public Task<ExperienceDeletionResult> DeleteAsync(
            string experienceId,
            string scopeId,
            string operationId,
            string reasonCode,
            CancellationToken cancellationToken) =>
            inner.DeleteAsync(experienceId, scopeId, operationId, reasonCode, cancellationToken);
    }
}
