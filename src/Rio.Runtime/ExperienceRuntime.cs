using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Rio.Agent;
using Rio.Core;
using Rio.Experience;
using Rio.Memory;

namespace Rio.Runtime;

/// <summary>
/// Runtime configuration for automatic terminal-task experience recording. Recording is disabled
/// by default. When enabled, the composition root supplies one explicit existing scope; enabling
/// experience recording ensures that scope exists without enabling automatic memory extraction.
/// </summary>
public sealed record ExperienceRuntimeOptions
{
    public bool Enabled { get; init; }

    /// <summary>
    /// Explicit scope identifier configured by the runtime operator. No default scope is
    /// invented by the application; enabling recording requires a valid non-empty value.
    /// </summary>
    public string ScopeId { get; init; } = string.Empty;

    public void Validate()
    {
        if (Enabled)
        {
            ExperiencePolicy.ValidateScopeId(ScopeId);
        }
    }
}

/// <summary>
/// Runtime coordinator that turns terminal task rows into idempotent durable experiences. It is a
/// narrow application adapter between the task lifecycle, the agent report format and the
/// experience port. Objective text and task state come from durable task rows; report details are
/// read defensively and only structured, verified fields contribute to bounded summaries. The
/// coordinator never exposes raw error messages, model output or transcripts.
/// </summary>
public sealed class ExperienceRuntimeCoordinator(
    ITaskRepository repository,
    IExperienceStore store,
    IExperienceLifecycleJournal journal,
    IMemoryStore memoryStore,
    IClock clock,
    IIdGenerator ids,
    ExperienceRuntimeOptions options,
    ILogger<ExperienceRuntimeCoordinator> logger)
{
    private const int MaximumReconcileBatch = 1_000;
    private const int MaximumSummaryIds = 8;
    private const int MaximumSafeCodeLength = 64;
    private const int Importance = 50;

    // The follow-up contract requires a non-empty opaque priority value but defines no
    // vocabulary and the execution report carries no priority. This explicit sentinel records
    // that no priority was supplied instead of inventing one.
    private const string UnspecifiedFollowUpPriority = "unspecified";

    public bool IsEnabled => options.Enabled;

    internal IExperienceStore Store => store;

    internal ExperienceRuntimeOptions Options => options;

    /// <summary>
    /// Ensures the configured experience scope exists and records pending markers for tasks that
    /// were nonterminal before startup recovery. Must run after database initialization and before
    /// unclean-shutdown recovery.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        options.Validate();
        await memoryStore.EnsureScopeAsync(
            MemoryScopeKind.User, options.ScopeId, null, null, cancellationToken)
            .ConfigureAwait(false);
        await journal.MarkNonTerminalTasksPendingAsync(
            NewAttemptId(), clock.UtcNow, cancellationToken).ConfigureAwait(false);
        logger.LogInformation(
            "Experience recording initialized for scope {ScopeId}; nonterminal tasks were marked for recovery.",
            options.ScopeId);
    }

    /// <summary>
    /// Records an idempotent experience for a terminal task. Failures never throw to task workers
    /// or request handlers: they are logged without task content and remain retryable through the
    /// durable pending marker at the next safe reconciliation.
    /// </summary>
    public async Task<TaskExperience?> RecordTerminalTaskAsync(
        TaskDocument task,
        CancellationToken cancellationToken = default)
    {
        if (!options.Enabled || !IsExperienceTerminal(task.State))
        {
            return null;
        }

        try
        {
            var experience = await RecordCoreAsync(task, cancellationToken).ConfigureAwait(false);
            logger.LogInformation(
                "Task {TaskId} recorded experience {ExperienceId} with outcome {Outcome}.",
                task.TaskId, experience.ExperienceId, ExperiencePolicy.ToWire(experience.Outcome));
            return experience;
        }
        catch (ExperienceDeletedException)
        {
            logger.LogWarning(
                "Experience identity for task {TaskId} was deleted earlier; creation was not repeated.",
                task.TaskId);
            return null;
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Experience creation failed for task {TaskId}: {ErrorType}",
                task.TaskId, exception.GetType().Name);
            // Keep the task terminal and preserve retryability. The marker is idempotent and, if a
            // pre-transition marker was missing or failed, this best-effort fallback still lets the
            // next startup reconciliation retry creation.
            await MarkPendingAsync(task.TaskId, CancellationToken.None).ConfigureAwait(false);
            return null;
        }
    }

    /// <summary>Loads the terminal task and records its experience without throwing.</summary>
    public async Task<TaskExperience?> RecordTerminalTaskAsync(
        string taskId,
        CancellationToken cancellationToken = default)
    {
        if (!options.Enabled)
        {
            return null;
        }

        TaskDocument? task;
        try
        {
            task = await repository.GetTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Could not load task {TaskId} for experience creation: {ErrorType}",
                taskId, exception.GetType().Name);
            return null;
        }

        return task is null
            ? null
            : await RecordTerminalTaskAsync(task, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Best-effort durable pending marker written before processing or terminal transition. Marker
    /// failures are logged and never change the task outcome.
    /// </summary>
    public async Task MarkPendingAsync(string taskId, CancellationToken cancellationToken = default)
    {
        if (!options.Enabled)
        {
            return;
        }

        try
        {
            await journal.MarkCreationPendingAsync(taskId, NewAttemptId(), clock.UtcNow, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Could not record pending experience marker for task {TaskId}: {ErrorType}",
                taskId, exception.GetType().Name);
        }
    }

    /// <summary>
    /// Reconciles terminal tasks that carry a pending marker but have no experience row. Missing
    /// experiences fail independently and stay pending; tasks that were terminal before enablement
    /// have no marker and are never backfilled by this path.
    /// </summary>
    public async Task<int> ReconcileAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return 0;
        }

        IReadOnlyList<string> taskIds;
        try
        {
            taskIds = await journal.ListUnresolvedTaskIdsAsync(MaximumReconcileBatch, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Experience reconciliation could not read pending task markers: {ErrorType}",
                exception.GetType().Name);
            return 0;
        }

        var recorded = 0;
        foreach (var taskId in taskIds)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var experience = await RecordTerminalTaskAsync(taskId, cancellationToken).ConfigureAwait(false);
            if (experience is not null)
            {
                recorded++;
            }
        }

        logger.LogInformation(
            "Experience reconciliation examined {CandidateCount} pending task(s); {RecordedCount} experience(s) available.",
            taskIds.Count, recorded);
        return recorded;
    }

    private async Task<TaskExperience> RecordCoreAsync(
        TaskDocument task,
        CancellationToken cancellationToken)
    {
        var report = ReadAgentReport(task);
        var outcome = MapOutcome(task.State, report?.RunState);
        var errorCode = task.Error is null ? null : SafeCode(task.Error.Code);
        var (executionSummary, outcomeSummary) = BuildSummaries(task, report, outcome, errorCode);
        var followUps = outcome == ExperienceOutcome.Partial
            ? BuildPartialFollowUps(report, options.ScopeId)
            : [];
        var draft = new ExperienceDraft
        {
            TaskId = task.TaskId,
            SessionId = task.SessionId,
            ScopeId = options.ScopeId,
            Objective = task.InputText,
            StartedUtc = task.StartedUtc,
            CompletedUtc = task.UpdatedUtc,
            Outcome = outcome,
            ExecutionSummary = executionSummary,
            OutcomeSummary = outcomeSummary,
            Importance = Importance,
            Sensitivity = ExperienceSensitivity.Normal,
            RetentionClass = ExperienceRetentionClass.Long,
            SourceTrust = ExperienceSourceTrust.System,
            PolicyVersion = ExperiencePolicy.CurrentPolicyVersion,
            LastVerifiedUtc = outcome is ExperienceOutcome.Succeeded or ExperienceOutcome.Partial
                ? task.UpdatedUtc
                : null,
            DerivedStale = false,
            AttemptId = NewAttemptId(),
            FollowUps = followUps
        };

        return await store.RecordAsync(draft, cancellationToken).ConfigureAwait(false);
    }

    private string NewAttemptId()
    {
        var generated = ids.NewId();
        return IsValidAttemptId(generated)
            ? generated
            : "runtime-" + Guid.NewGuid().ToString("N");
    }

    private static bool IsValidAttemptId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(character =>
            character is >= 'A' and <= 'Z' ||
            character is >= 'a' and <= 'z' ||
            character is >= '0' and <= '9' ||
            character is '.' or '_' or ':' or '-');

    private static bool IsExperienceTerminal(TaskState state) =>
        state is TaskState.Succeeded or TaskState.Failed or TaskState.Canceled or
            TaskState.Interrupted or TaskState.NeedsReview;

    private static ExperienceOutcome MapOutcome(TaskState state, string? reportRunState)
    {
        if (state == TaskState.Interrupted)
        {
            return ExperienceOutcome.Interrupted;
        }

        if (string.Equals(reportRunState, nameof(AgentRunState.Partial), StringComparison.Ordinal))
        {
            return ExperienceOutcome.Partial;
        }

        if (string.Equals(reportRunState, nameof(AgentRunState.OutcomeUnknown), StringComparison.Ordinal))
        {
            return ExperienceOutcome.Failed;
        }

        if (state == TaskState.Canceled ||
            string.Equals(reportRunState, nameof(AgentRunState.Canceled), StringComparison.Ordinal))
        {
            return ExperienceOutcome.Canceled;
        }

        if (state == TaskState.Succeeded &&
            (reportRunState is null ||
             string.Equals(reportRunState, nameof(AgentRunState.Succeeded), StringComparison.Ordinal)))
        {
            return ExperienceOutcome.Succeeded;
        }

        return ExperienceOutcome.Failed;
    }

    private static (string ExecutionSummary, string OutcomeSummary) BuildSummaries(
        TaskDocument task,
        AgentReportView? report,
        ExperienceOutcome outcome,
        string? safeErrorCode)
    {
        if (report is not null)
        {
            return (BuildAgentExecutionSummary(report, outcome), BuildAgentOutcomeSummary(report, outcome));
        }

        return task.State switch
        {
            TaskState.Succeeded => BuildTaskSuccessSummaries(task),
            TaskState.Failed => (
                "Runtime task reached a failed terminal state without a structured execution report.",
                safeErrorCode is null ? "Task failed." : $"Task failed ({safeErrorCode})."),
            TaskState.Canceled => (
                "Runtime task was canceled before a structured completion report was recorded.",
                "Task was canceled before completion."),
            TaskState.Interrupted => (
                "Task was interrupted by a runtime restart and was not resumed.",
                "Task did not complete before interruption; automatic resume is disabled."),
            TaskState.NeedsReview => (
                "Task was classified for review and no verified completion was recorded.",
                "Task requires review and is not recorded as successful."),
            _ => (
                "Runtime task reached an unexpected terminal state.",
                "Task outcome is not recorded as success.")
        };
    }

    private static (string ExecutionSummary, string OutcomeSummary) BuildTaskSuccessSummaries(
        TaskDocument task)
    {
        if (task.Result is { ValueKind: JsonValueKind.Object } result &&
            result.TryGetProperty("kind", out var kindElement) &&
            kindElement.ValueKind == JsonValueKind.String)
        {
            var kind = kindElement.GetString();
            if (string.Equals(kind, "clarification", StringComparison.Ordinal))
            {
                return (
                    "Runtime task completed with a clarification response.",
                    "Task succeeded with a clarification response.");
            }

            if (string.Equals(kind, "plan_proposal", StringComparison.Ordinal))
            {
                var stepCount = result.TryGetProperty("steps", out var steps) &&
                    steps.ValueKind == JsonValueKind.Array
                    ? steps.GetArrayLength()
                    : 0;
                return (
                    $"Runtime task completed with a plan proposal containing {stepCount.ToString(CultureInfo.InvariantCulture)} step(s).",
                    "Task succeeded with a plan proposal.");
            }
        }

        return (
            "Runtime task completed through the configured task worker.",
            "Task succeeded.");
    }

    private static string BuildAgentExecutionSummary(AgentReportView report, ExperienceOutcome outcome)
    {
        var builder = new StringBuilder();
        builder.Append("Agent report run state: ")
            .Append(report.RunState)
            .Append('.');

        foreach (var status in report.StepStatuses.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            if (status.Value > 0)
            {
                builder.Append(' ')
                    .Append(status.Key)
                    .Append(" steps: ")
                    .Append(status.Value.ToString(CultureInfo.InvariantCulture))
                    .Append('.');
            }
        }

        AppendIds(builder, "Completed", report.Completed);
        AppendIds(builder, "Failed or unverified", report.Failed);
        AppendIds(builder, "Pending", report.Pending);
        AppendIds(builder, "Awaiting approval", report.AwaitingApproval);
        if (outcome == ExperienceOutcome.Partial && report.Completed.Count > 0)
        {
            builder.Append(" Last verified step: ")
                .Append(report.Completed[^1])
                .Append('.');
        }

        return builder.ToString();
    }

    private static void AppendIds(StringBuilder builder, string label, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        builder.Append(' ')
            .Append(label)
            .Append(": ")
            .Append(string.Join(", ", ids.Take(MaximumSummaryIds)));
        if (ids.Count > MaximumSummaryIds)
        {
            builder.Append(", ...");
        }

        builder.Append('.');
    }

    private static string BuildAgentOutcomeSummary(AgentReportView report, ExperienceOutcome outcome)
    {
        if (outcome == ExperienceOutcome.Interrupted)
        {
            return "Task was interrupted before completion; automatic resume is disabled.";
        }

        if (outcome == ExperienceOutcome.Partial)
        {
            return report.Completed.Count == 0
                ? "Agent run partially completed; remaining work is incomplete and not recorded as successful."
                : $"Agent run partially completed; last verified step: {report.Completed[^1]}. Remaining work is incomplete.";
        }

        if (outcome == ExperienceOutcome.Canceled)
        {
            return report.Completed.Count == 0
                ? "Agent run was canceled before completion."
                : "Agent run was canceled; verified completed steps remain recorded.";
        }

        if (string.Equals(report.RunState, nameof(AgentRunState.OutcomeUnknown), StringComparison.Ordinal))
        {
            return "Agent run outcome is unknown; a side effect may have occurred and is not recorded as successful.";
        }

        if (string.Equals(report.RunState, nameof(AgentRunState.Denied), StringComparison.Ordinal))
        {
            return "Agent run was denied by policy.";
        }

        if (string.Equals(report.RunState, nameof(AgentRunState.Blocked), StringComparison.Ordinal))
        {
            return "Agent run was blocked before completion.";
        }

        if (string.Equals(report.RunState, nameof(AgentRunState.AwaitingApproval), StringComparison.Ordinal))
        {
            return "Agent run requires approval and did not complete.";
        }

        if (outcome == ExperienceOutcome.Succeeded &&
            string.Equals(report.RunState, nameof(AgentRunState.Succeeded), StringComparison.Ordinal))
        {
            return "Agent run succeeded.";
        }

        if (string.Equals(report.RunState, nameof(AgentRunState.Failed), StringComparison.Ordinal))
        {
            return "Agent run failed.";
        }

        return "Agent run did not complete successfully.";
    }

    private static IReadOnlyList<FollowUpDraft> BuildPartialFollowUps(
        AgentReportView? report,
        string scopeId)
    {
        if (report is null)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var followUps = new List<FollowUpDraft>();
        foreach (var step in report.Steps)
        {
            if (!seen.Add(step.StepId))
            {
                continue;
            }

            // Only known-unfinished step states become open follow-ups. Completed/verified steps
            // never do. OutcomeUnknown is deliberately excluded: the work was attempted and may
            // have had an external effect, so it must not be represented as retryable pending work.
            // Denied, Canceled and inconsistent Running states also produce no follow-up.
            var text = step.Status switch
            {
                AgentStepStatus.Pending => $"Unfinished step is pending: {step.StepId}.",
                AgentStepStatus.Failed => $"Unfinished step failed: {step.StepId}.",
                AgentStepStatus.VerificationFailed =>
                    $"Unfinished step failed verification: {step.StepId}.",
                AgentStepStatus.Skipped => $"Unfinished step was skipped: {step.StepId}.",
                AgentStepStatus.AwaitingApproval =>
                    $"Unfinished step is awaiting approval: {step.StepId}.",
                _ => null
            };
            if (text is null)
            {
                continue;
            }

            followUps.Add(new FollowUpDraft
            {
                SourceKind = FollowUpSourceKind.Experience,
                SourceRef = step.StepId,
                ScopeId = scopeId,
                Text = text,
                DueUtc = null,
                Priority = UnspecifiedFollowUpPriority,
                State = FollowUpState.Open,
                DecidedBy = null
            });
        }

        return followUps;
    }

    private static AgentReportView? ReadAgentReport(TaskDocument task)
    {
        if (task.Result is not { ValueKind: JsonValueKind.Object } result)
        {
            return null;
        }

        try
        {
            if (!TryGetString(result, "kind", out var kind) ||
                !string.Equals(kind, AgentExecutionReport.ReportKind, StringComparison.Ordinal) ||
                !string.Equals(TryGetString(result, "taskId", out var reportTaskId) ? reportTaskId : null,
                    task.TaskId, StringComparison.Ordinal) ||
                !result.TryGetProperty("schemaVersion", out var schemaElement) ||
                schemaElement.ValueKind != JsonValueKind.Number ||
                !schemaElement.TryGetInt32(out var schemaVersion) ||
                schemaVersion != 1 ||
                !TryGetString(result, "runState", out var runStateText) ||
                !Enum.TryParse<AgentRunState>(runStateText, ignoreCase: false, out var runState) ||
                !Enum.IsDefined(runState) ||
                !string.Equals(runState.ToString(), runStateText, StringComparison.Ordinal))
            {
                return null;
            }

            var completed = ReadSafeIds(result, "completed");
            var failed = ReadSafeIds(result, "failed");
            var pending = ReadSafeIds(result, "pending");
            var awaitingApproval = ReadSafeIds(result, "awaitingApproval");
            var stepStatuses = new Dictionary<string, int>(StringComparer.Ordinal);
            var stepStatusById = new Dictionary<string, AgentStepStatus>(StringComparer.Ordinal);
            var stepOrder = new List<string>();
            var conflictingStepIds = new HashSet<string>(StringComparer.Ordinal);
            if (result.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array)
            {
                foreach (var step in steps.EnumerateArray())
                {
                    if (step.ValueKind != JsonValueKind.Object ||
                        !TryGetString(step, "status", out var status) ||
                        !IsSafeReference(status) ||
                        !Enum.TryParse<AgentStepStatus>(status, ignoreCase: false, out var parsedStatus) ||
                        !Enum.IsDefined(parsedStatus) ||
                        !string.Equals(parsedStatus.ToString(), status, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var safeStatus = parsedStatus.ToString();
                    stepStatuses[safeStatus] = stepStatuses.TryGetValue(safeStatus, out var count) ? count + 1 : 1;
                    if (!TryGetString(step, "stepId", out var stepId) || !IsSafeReference(stepId))
                    {
                        continue;
                    }

                    if (stepStatusById.TryGetValue(stepId!, out var observedStatus))
                    {
                        if (observedStatus != parsedStatus)
                        {
                            conflictingStepIds.Add(stepId!);
                        }
                    }
                    else
                    {
                        stepStatusById[stepId!] = parsedStatus;
                        stepOrder.Add(stepId!);
                    }
                }
            }

            var stepLinks = new List<AgentReportStep>(stepOrder.Count);
            foreach (var stepId in stepOrder)
            {
                if (!conflictingStepIds.Contains(stepId))
                {
                    stepLinks.Add(new AgentReportStep(stepId, stepStatusById[stepId]));
                }
            }

            return new AgentReportView(
                runState.ToString(), completed, failed, pending, awaitingApproval, stepStatuses,
                stepLinks);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> ReadSafeIds(JsonElement report, string propertyName)
    {
        if (!report.TryGetProperty(propertyName, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var ids = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var value = item.GetString();
            if (IsSafeReference(value))
            {
                ids.Add(value!);
            }
        }

        return ids;
    }

    private static string? SafeCode(string? code)
    {
        if (string.IsNullOrEmpty(code) ||
            code.Length > MaximumSafeCodeLength ||
            code[0] is < 'a' or > 'z' ||
            !code.All(character =>
                character is >= 'a' and <= 'z' ||
                character is >= '0' and <= '9' ||
                character is '_' or '.' or '-') ||
            CredentialInputDetector.ContainsCredentialLikeContent(code))
        {
            return null;
        }

        return code;
    }

    private static bool IsSafeReference(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 64 &&
        value.All(character =>
            character is >= 'A' and <= 'Z' ||
            character is >= 'a' and <= 'z' ||
            character is >= '0' and <= '9' ||
            character is '.' or '_' or ':' or '-') &&
        !CredentialInputDetector.ContainsCredentialLikeContent(value);

    private static bool TryGetString(JsonElement element, string propertyName, out string? value)
    {
        value = null;
        if (!element.TryGetProperty(propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString();
        return value is not null;
    }

    private sealed record AgentReportStep(string StepId, AgentStepStatus Status);

    private sealed record AgentReportView(
        string RunState,
        IReadOnlyList<string> Completed,
        IReadOnlyList<string> Failed,
        IReadOnlyList<string> Pending,
        IReadOnlyList<string> AwaitingApproval,
        IReadOnlyDictionary<string, int> StepStatuses,
        IReadOnlyList<AgentReportStep> Steps);
}
