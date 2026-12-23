using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Rio.Agent;

namespace Rio.Persistence;

/// <summary>
/// Durable agent execution store backed by the existing Phase 1 SQLite schema. Plan and
/// step progress are stored in the versioned checkpoint document; step rows in
/// <c>TaskSteps</c> are kept in sync for queryability; execution intents and outcomes are
/// appended to <c>AuditEvents</c>. No schema migration is required, so Phase 1 databases
/// remain readable.
/// </summary>
public sealed class SqliteAgentExecutionStore(SqliteDatabase database) : IAgentExecutionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 32
    };

    public async Task<AgentRunSnapshot?> LoadAsync(string taskId, CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT checkpoint_json FROM Checkpoints WHERE task_id=$task;";
        command.Parameters.AddWithValue("$task", taskId);
        var json = (string?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 });
        if (!document.RootElement.TryGetProperty("agent", out var agent))
        {
            return null;
        }

        var snapshot = agent.Deserialize<AgentRunSnapshot>(JsonOptions)
            ?? throw new InvalidDataException("Agent checkpoint did not contain a valid execution snapshot.");
        var detachedPlan = snapshot.Plan with
        {
            Steps = snapshot.Plan.Steps
                .Select(step => step with { Arguments = step.Arguments.Clone() })
                .ToList()
        };
        return snapshot with { Plan = detachedPlan };
    }

    public async Task SavePlanAsync(
        string taskId,
        AgentPlan plan,
        string planHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();

        var snapshot = new AgentRunSnapshot(
            plan,
            planHash,
            AgentRunState.Planned,
            plan.Steps.Select(step => new AgentStepState(step.StepId, AgentStepStatus.Pending, 0, null, null)).ToList(),
            []);
        await UpsertStepsAsync(connection, transaction, taskId, snapshot, cancellationToken).ConfigureAwait(false);
        await WriteCheckpointAsync(connection, transaction, taskId, snapshot, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveSnapshotAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        await UpsertStepsAsync(connection, transaction, taskId, snapshot, cancellationToken).ConfigureAwait(false);
        await WriteCheckpointAsync(connection, transaction, taskId, snapshot, now, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AppendAuditAsync(
        string taskId,
        string eventType,
        string detailsJson,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = database.CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO AuditEvents(task_id,event_type,correlation_id,details_json,created_utc)
            VALUES ($task,$type,NULL,$details,$now);
            """;
        command.Parameters.AddWithValue("$task", taskId);
        command.Parameters.AddWithValue("$type", eventType);
        command.Parameters.AddWithValue("$details", detailsJson);
        command.Parameters.AddWithValue("$now", Format(now));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task UpsertStepsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        AgentRunSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        foreach (var step in snapshot.Plan.Steps)
        {
            var state = snapshot.Steps.FirstOrDefault(candidate => candidate.StepId == step.StepId)
                ?? throw new InvalidDataException("Agent snapshot did not contain a state for every plan step.");
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO TaskSteps(task_id,step_id,description,dependencies_json,expected_outcome,status)
                VALUES ($task,$step,$description,$dependencies,$expected,$status)
                ON CONFLICT(task_id,step_id) DO UPDATE SET
                    description=excluded.description,
                    dependencies_json=excluded.dependencies_json,
                    expected_outcome=excluded.expected_outcome,
                    status=excluded.status;
                """;
            command.Parameters.AddWithValue("$task", taskId);
            command.Parameters.AddWithValue("$step", step.StepId);
            command.Parameters.AddWithValue("$description", step.Description);
            command.Parameters.AddWithValue("$dependencies", JsonSerializer.Serialize(step.DependsOn));
            command.Parameters.AddWithValue("$expected", step.ExpectedOutcome);
            command.Parameters.AddWithValue("$status", StepStatusName(state.Status));
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task WriteCheckpointAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string taskId,
        AgentRunSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var checkpoint = JsonSerializer.Serialize(new { phase = "agent", agent = snapshot }, JsonOptions);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Checkpoints(task_id,checkpoint_json,updated_utc) VALUES ($task,$checkpoint,$now)
            ON CONFLICT(task_id) DO UPDATE SET
                checkpoint_json=excluded.checkpoint_json,
                updated_utc=excluded.updated_utc;
            """;
        command.Parameters.AddWithValue("$task", taskId);
        command.Parameters.AddWithValue("$checkpoint", checkpoint);
        command.Parameters.AddWithValue("$now", Format(now));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string StepStatusName(AgentStepStatus status) => status switch
    {
        AgentStepStatus.Pending => "pending",
        AgentStepStatus.AwaitingApproval => "awaiting_approval",
        AgentStepStatus.Running => "running",
        AgentStepStatus.Succeeded => "succeeded",
        AgentStepStatus.Verified => "verified",
        AgentStepStatus.Failed => "failed",
        AgentStepStatus.VerificationFailed => "verification_failed",
        AgentStepStatus.Denied => "denied",
        AgentStepStatus.Skipped => "skipped",
        AgentStepStatus.OutcomeUnknown => "outcome_unknown",
        AgentStepStatus.Canceled => "canceled",
        _ => throw new ArgumentOutOfRangeException(nameof(status))
    };

    private static string Format(DateTimeOffset time) => time.ToUniversalTime().ToString("O");
}
