using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rio.Contracts;
using Rio.Core;

namespace Rio.Persistence;

public sealed class IdempotencyConflictException()
    : InvalidOperationException("The client submission ID was already used for a different text payload.");

public sealed class TaskNotCancellableException()
    : InvalidOperationException("Task is not cancellable in its current state.");

public sealed class RuntimeQueueFullException()
    : InvalidOperationException("The runtime task queue is at capacity.");

public sealed class SqliteTaskRepository(SqliteDatabase database, IClock? clock = null) : ITaskRepository
{
    public const int MaximumOutstandingTasks = 32;
    private static readonly JsonSerializerOptions JsonOptions = ContractJson.Options;
    private IClock Clock { get; } = clock ?? SystemClock.Instance;

    public async Task<CreateSubmissionResult> CreateSubmissionAsync(
        string clientSubmissionId,
        string inputText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientSubmissionId) || clientSubmissionId.Length > 128)
        {
            throw new ArgumentException("Client submission ID is invalid.", nameof(clientSubmissionId));
        }

        ReasoningLimits.ValidateInput(inputText);
        var payloadHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(inputText)));

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();

        var existing = await FindBySubmissionIdAsync(
            connection, transaction, clientSubmissionId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(existing.Value.PayloadHash),
                Convert.FromHexString(payloadHash)))
            {
                throw new IdempotencyConflictException();
            }

            var existingTask = await GetTaskAsync(
                connection, transaction, existing.Value.TaskId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Idempotency record points to a missing task.");
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new CreateSubmissionResult(existingTask, false);
        }

        await using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = """
                SELECT COUNT(*) FROM Tasks
                WHERE state IN ('queued','running','cancel_requested');
                """;
            var outstanding = Convert.ToInt32(await count.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
            if (outstanding >= MaximumOutstandingTasks)
            {
                throw new RuntimeQueueFullException();
            }
        }

        var taskId = Guid.NewGuid().ToString("N");
        var sessionId = Guid.NewGuid().ToString("N");
        var now = Clock.UtcNow;
        await ExecuteAsync(connection, transaction,
            "INSERT INTO Sessions(session_id, created_utc) VALUES ($session, $now);",
            cancellationToken, ("$session", sessionId), ("$now", Format(now))).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO Tasks(task_id, session_id, client_submission_id, payload_hash, state, created_utc, updated_utc)
            VALUES ($task, $session, $submission, $hash, 'queued', $now, $now);
            """, cancellationToken,
            ("$task", taskId), ("$session", sessionId), ("$submission", clientSubmissionId),
            ("$hash", payloadHash), ("$now", Format(now))).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO Messages(message_id, task_id, session_id, role, content, created_utc)
            VALUES ($message, $task, $session, 'user', $content, $now);
            """, cancellationToken,
            ("$message", Guid.NewGuid().ToString("N")), ("$task", taskId),
            ("$session", sessionId), ("$content", inputText), ("$now", Format(now))).ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, """
            INSERT INTO Checkpoints(task_id, checkpoint_json, updated_utc)
            VALUES ($task, '{"phase":"accepted"}', $now);
            """, cancellationToken, ("$task", taskId), ("$now", Format(now))).ConfigureAwait(false);
        await InsertTransitionAsync(connection, transaction, taskId, null, TaskState.Queued, "submitted", now, cancellationToken)
            .ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, taskId, "task.submitted", clientSubmissionId,
            """{"source":"developer_cli"}""", now, cancellationToken).ConfigureAwait(false);

        var created = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("New task could not be read inside its transaction.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new CreateSubmissionResult(created, true);
    }

    public async Task<TaskDocument?> GetTaskAsync(string taskId, CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await GetTaskAsync(connection, null, taskId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TaskDocument?> TryClaimNextQueuedAsync(CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();

        string? taskId;
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT task_id FROM Tasks WHERE state='queued' ORDER BY created_utc, task_id LIMIT 1;";
            taskId = (string?)await select.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        if (taskId is null)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var now = Clock.UtcNow;
        var changed = await ExecuteAsync(connection, transaction, """
            UPDATE Tasks SET state='running', updated_utc=$now
            WHERE task_id=$task AND state='queued';
            """, cancellationToken, ("$now", Format(now)), ("$task", taskId)).ConfigureAwait(false);
        if (changed != 1)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await InsertTransitionAsync(connection, transaction, taskId, TaskState.Queued, TaskState.Running, "worker_claimed", now, cancellationToken)
            .ConfigureAwait(false);
        await UpdateCheckpointAsync(connection, transaction, taskId, """{"phase":"reasoning"}""", now, cancellationToken)
            .ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, taskId, "task.processing_started", null,
            """{"worker":"runtime"}""", now, cancellationToken).ConfigureAwait(false);
        var claimed = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return claimed;
    }

    public async Task<TaskDocument?> RequestCancellationAsync(string taskId, CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var task = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false);
        if (task is null || TaskStateMachine.IsTerminal(task.State))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return task;
        }

        if (task.State is not (TaskState.Queued or TaskState.Running or TaskState.CancelRequested))
        {
            throw new TaskNotCancellableException();
        }

        var now = Clock.UtcNow;
        if (task.State == TaskState.Queued)
        {
            await SetStateAsync(connection, transaction, taskId, TaskState.Queued, TaskState.CancelRequested, now, cancellationToken)
                .ConfigureAwait(false);
            await InsertTransitionAsync(connection, transaction, taskId, TaskState.Queued, TaskState.CancelRequested, "user_cancel_requested", now, cancellationToken)
                .ConfigureAwait(false);
            await SetStateAsync(connection, transaction, taskId, TaskState.CancelRequested, TaskState.Canceled, now, cancellationToken)
                .ConfigureAwait(false);
            await InsertTransitionAsync(connection, transaction, taskId, TaskState.CancelRequested, TaskState.Canceled, "canceled_before_processing", now, cancellationToken)
                .ConfigureAwait(false);
            await UpdateCheckpointAsync(connection, transaction, taskId, """{"phase":"canceled"}""", now, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (task.State == TaskState.Running)
        {
            await SetStateAsync(connection, transaction, taskId, TaskState.Running, TaskState.CancelRequested, now, cancellationToken)
                .ConfigureAwait(false);
            await InsertTransitionAsync(connection, transaction, taskId, TaskState.Running, TaskState.CancelRequested, "user_cancel_requested", now, cancellationToken)
                .ConfigureAwait(false);
        }

        await ExecuteAsync(connection, transaction, """
            UPDATE Tasks SET cancellation_requested=1, updated_utc=$now WHERE task_id=$task;
            """, cancellationToken, ("$now", Format(now)), ("$task", taskId)).ConfigureAwait(false);
        await InsertAuditAsync(connection, transaction, taskId, "task.cancellation_requested", null,
            """{"source":"developer_cli"}""", now, cancellationToken).ConfigureAwait(false);
        var updated = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<TaskDocument> CompleteAsync(
        string taskId,
        TaskState terminalState,
        JsonElement? result,
        IpcError? error,
        CancellationToken cancellationToken)
    {
        if (terminalState is not (TaskState.Succeeded or TaskState.Failed or TaskState.Canceled))
        {
            throw new ArgumentOutOfRangeException(nameof(terminalState), "Completion must use a terminal task state.");
        }

        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var task = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("Task was not found.");
        if (TaskStateMachine.IsTerminal(task.State))
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return task;
        }

        var cancellationRequested = task.CancellationRequested || task.State == TaskState.CancelRequested;
        var isAgentReport = IsAgentExecutionReport(result);
        // Cancellation normally wins, preserving Phase 1 behavior. An agent report is the
        // exception: it can prove that a side-effecting step was attempted, so it must not be
        // overwritten with a generic canceled outcome that hides uncertainty.
        var finalState = cancellationRequested && !isAgentReport ? TaskState.Canceled : terminalState;
        TaskStateMachine.EnsureTransition(task.State, finalState);
        var now = Clock.UtcNow;
        // A structured agent report is durable for success, failure and cancellation so that
        // completed, failed, uncertain and pending steps remain inspectable through get-task.
        var resultJson = result is not null &&
            (finalState is TaskState.Succeeded or TaskState.Failed ||
             (isAgentReport && finalState == TaskState.Canceled))
            ? result.Value.GetRawText()
            : null;
        var storedError = finalState == TaskState.Canceled ? null : error;
        await ExecuteAsync(connection, transaction, """
            UPDATE Tasks SET state=$state, updated_utc=$now, result_json=$result,
                error_code=$errorCode, error_message=$errorMessage
            WHERE task_id=$task AND state=$oldState;
            """, cancellationToken,
            ("$state", StateName(finalState)), ("$now", Format(now)), ("$result", resultJson),
            ("$errorCode", storedError?.Code), ("$errorMessage", storedError?.Message),
            ("$task", taskId), ("$oldState", StateName(task.State))).ConfigureAwait(false);
        await InsertTransitionAsync(connection, transaction, taskId, task.State, finalState,
            finalState == TaskState.Canceled ? "cancellation_completed" : "processing_completed", now, cancellationToken)
            .ConfigureAwait(false);
        await UpdateCheckpointAsync(connection, transaction, taskId,
            await BuildCompletionCheckpointAsync(connection, transaction, taskId, StateName(finalState), cancellationToken)
                .ConfigureAwait(false), now, cancellationToken).ConfigureAwait(false);

        if (finalState == TaskState.Succeeded && result is { } resultElement &&
            resultElement.TryGetProperty("kind", out var kind) && kind.GetString() == "plan_proposal")
        {
            await InsertPlanStepsAsync(connection, transaction, taskId, resultElement, cancellationToken).ConfigureAwait(false);
        }

        await InsertAuditAsync(connection, transaction, taskId, "task." + StateName(finalState), null,
            JsonSerializer.Serialize(new { errorCode = storedError?.Code }), now, cancellationToken).ConfigureAwait(false);
        var completed = await GetTaskAsync(connection, transaction, taskId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Completed task disappeared.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return completed;
    }

    private static bool IsAgentExecutionReport(JsonElement? result) =>
        result is { ValueKind: JsonValueKind.Object } candidate &&
        candidate.TryGetProperty("kind", out var kind) &&
        kind.ValueKind == JsonValueKind.String &&
        string.Equals(kind.GetString(), AgentExecutionReportKind, StringComparison.Ordinal);

    private const string AgentExecutionReportKind = "agent_execution";

    public async Task RecoverAfterUncleanShutdownAsync(CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        var pending = new List<(string Id, TaskState State)>();
        await using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = "SELECT task_id,state FROM Tasks WHERE state IN ('queued','running','cancel_requested') ORDER BY created_utc;";
            await using var reader = await select.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                pending.Add((reader.GetString(0), ParseState(reader.GetString(1))));
            }
        }

        foreach (var task in pending)
        {
            var now = Clock.UtcNow;
            TaskStateMachine.EnsureTransition(task.State, TaskState.Interrupted);
            await SetStateAsync(connection, transaction, task.Id, task.State, TaskState.Interrupted, now, cancellationToken)
                .ConfigureAwait(false);
            await InsertTransitionAsync(connection, transaction, task.Id, task.State, TaskState.Interrupted,
                "process_restart_no_automatic_resume", now, cancellationToken).ConfigureAwait(false);
            var agent = await TryReadAgentCheckpointAsync(connection, transaction, task.Id, cancellationToken)
                .ConfigureAwait(false);
            var interruptedCheckpoint = agent is null
                ? """{"phase":"interrupted","automaticResume":false}"""
                : JsonSerializer.Serialize(new
                {
                    phase = "interrupted",
                    automaticResume = false,
                    agent = agent.Value
                });
            await UpdateCheckpointAsync(connection, transaction, task.Id,
                interruptedCheckpoint, now, cancellationToken).ConfigureAwait(false);
            await InsertAuditAsync(connection, transaction, task.Id, "task.interrupted", null,
                """{"automaticResume":false}""", now, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<(string TaskId, string PayloadHash)?> FindBySubmissionIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string submissionId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT task_id,payload_hash FROM Tasks WHERE client_submission_id=$submission;";
        command.Parameters.AddWithValue("$submission", submissionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? (reader.GetString(0), reader.GetString(1))
            : null;
    }

    private static async Task<TaskDocument?> GetTaskAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string taskId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT t.task_id,t.session_id,t.client_submission_id,t.state,t.created_utc,t.updated_utc,
                   t.result_json,t.error_code,t.error_message,t.cancellation_requested,
                   (SELECT m.content FROM Messages m WHERE m.task_id=t.task_id AND m.role='user' ORDER BY m.created_utc LIMIT 1),
                   (SELECT s.created_utc FROM StateTransitions s
                    WHERE s.task_id=t.task_id AND s.to_state='running'
                    ORDER BY s.created_utc, s.transition_id LIMIT 1)
            FROM Tasks t WHERE t.task_id=$task;
            """;
        command.Parameters.AddWithValue("$task", taskId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var resultJson = reader.IsDBNull(6) ? null : reader.GetString(6);
        JsonElement? result = resultJson is null ? null : JsonDocument.Parse(resultJson).RootElement.Clone();
        var error = reader.IsDBNull(7)
            ? null
            : new IpcError(reader.GetString(7), reader.IsDBNull(8) ? "Task failed." : reader.GetString(8));
        var inputText = reader.IsDBNull(10) ? string.Empty : reader.GetString(10);
        var startedUtc = reader.IsDBNull(11) ? (DateTimeOffset?)null : ParseTime(reader.GetString(11));
        return new TaskDocument(reader.GetString(0), reader.GetString(1), reader.GetString(2),
            inputText, ParseState(reader.GetString(3)), ParseTime(reader.GetString(4)),
            ParseTime(reader.GetString(5)), result, error, reader.GetInt64(9) != 0, startedUtc);
    }

    private static async Task InsertPlanStepsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        JsonElement result,
        CancellationToken cancellationToken)
    {
        if (!result.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var step in steps.EnumerateArray())
        {
            var stepId = step.GetProperty("stepId").GetString()!;
            var dependencies = step.GetProperty("dependsOn").GetRawText();
            await ExecuteAsync(connection, transaction, """
                INSERT INTO TaskSteps(task_id,step_id,description,dependencies_json,expected_outcome,status)
                VALUES ($task,$step,$description,$dependencies,$expected,'proposed');
                """, cancellationToken,
                ("$task", taskId), ("$step", stepId),
                ("$description", step.GetProperty("description").GetString()),
                ("$dependencies", dependencies),
                ("$expected", step.GetProperty("expectedOutcome").GetString())).ConfigureAwait(false);
        }
    }

    private static async Task SetStateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        TaskState from,
        TaskState to,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        TaskStateMachine.EnsureTransition(from, to);
        var changed = await ExecuteAsync(connection, transaction,
            "UPDATE Tasks SET state=$to,updated_utc=$now WHERE task_id=$task AND state=$from;",
            cancellationToken, ("$to", StateName(to)), ("$now", Format(now)),
            ("$task", taskId), ("$from", StateName(from))).ConfigureAwait(false);
        if (changed != 1)
        {
            throw new InvalidOperationException("Task state changed concurrently; transition was not applied.");
        }
    }

    private static async Task<string> BuildCompletionCheckpointAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        string phase,
        CancellationToken cancellationToken)
    {
        var agent = await TryReadAgentCheckpointAsync(connection, transaction, taskId, cancellationToken)
            .ConfigureAwait(false);
        if (agent is null)
        {
            return JsonSerializer.Serialize(new { phase });
        }

        // Keep durable agent progress inspectable after the task reaches a terminal state
        // while still recording the Phase 1 completion phase.
        return JsonSerializer.Serialize(new { phase, agent = agent.Value });
    }

    private static async Task<JsonElement?> TryReadAgentCheckpointAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT checkpoint_json FROM Checkpoints WHERE task_id=$task;";
        command.Parameters.AddWithValue("$task", taskId);
        var existing = (string?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(existing, new JsonDocumentOptions { MaxDepth = 32 });
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("agent", out var agent)
                ? agent.Clone()
                : null;
        }
        catch (JsonException)
        {
            // A malformed legacy checkpoint cannot contribute agent progress.
            return null;
        }
    }

    private static async Task UpdateCheckpointAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        string checkpoint,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await ExecuteAsync(connection, transaction, """
            INSERT INTO Checkpoints(task_id,checkpoint_json,updated_utc) VALUES ($task,$checkpoint,$now)
            ON CONFLICT(task_id) DO UPDATE SET checkpoint_json=excluded.checkpoint_json,updated_utc=excluded.updated_utc;
            """, cancellationToken, ("$task", taskId), ("$checkpoint", checkpoint), ("$now", Format(now))
        ).ConfigureAwait(false);

    private static async Task InsertTransitionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        TaskState? from,
        TaskState to,
        string reason,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await ExecuteAsync(connection, transaction, """
            INSERT INTO StateTransitions(task_id,from_state,to_state,reason,created_utc)
            VALUES ($task,$from,$to,$reason,$now);
            """, cancellationToken, ("$task", taskId), ("$from", from is null ? null : StateName(from.Value)),
            ("$to", StateName(to)), ("$reason", reason), ("$now", Format(now))).ConfigureAwait(false);

    private static async Task InsertAuditAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        string eventType,
        string? correlationId,
        string details,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        await ExecuteAsync(connection, transaction, """
            INSERT INTO AuditEvents(task_id,event_type,correlation_id,details_json,created_utc)
            VALUES ($task,$type,$correlation,$details,$now);
            """, cancellationToken, ("$task", taskId), ("$type", eventType),
            ("$correlation", correlationId), ("$details", details), ("$now", Format(now))).ConfigureAwait(false);

    private static async Task<int> ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken,
        params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string StateName(TaskState state) => state switch
    {
        TaskState.CancelRequested => "cancel_requested",
        TaskState.AwaitingApproval => "awaiting_approval",
        _ => state.ToString().ToLowerInvariant()
    };

    private static TaskState ParseState(string state) => state switch
    {
        "cancel_requested" => TaskState.CancelRequested,
        "awaiting_approval" => TaskState.AwaitingApproval,
        "queued" => TaskState.Queued,
        "running" => TaskState.Running,
        "succeeded" => TaskState.Succeeded,
        "failed" => TaskState.Failed,
        "canceled" => TaskState.Canceled,
        "interrupted" => TaskState.Interrupted,
        "needs_review" => TaskState.NeedsReview,
        _ => throw new InvalidDataException("Database contains an unknown task state.")
    };

    private static string Format(DateTimeOffset time) => time.ToUniversalTime().ToString("O");
    private static DateTimeOffset ParseTime(string value) => DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
