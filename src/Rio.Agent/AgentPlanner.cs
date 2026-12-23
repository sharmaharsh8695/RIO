using System.Text;
using System.Text.Json;
using Rio.Contracts;

namespace Rio.Agent;

public sealed record AgentPlanProposalResult(
    AgentPlan? Plan,
    IpcError? Error,
    int Attempts);

public interface IAgentPlanner
{
    Task<AgentPlanProposalResult> ProposeAsync(
        string goal,
        string requestId,
        DateTimeOffset taskDeadlineUtc,
        CancellationToken cancellationToken);
}

/// <summary>
/// Provider-neutral planner. It builds a bounded prompt from registered capability
/// descriptors, asks the configured provider for one JSON action plan, and validates the
/// result with the same strict contract used by deterministic tests. A malformed response
/// receives at most one non-side-effecting repair attempt. The planner never authorizes an
/// action; it only returns a validated proposal.
/// </summary>
public sealed class ModelAgentPlanner(
    IModelProvider provider,
    string modelReference,
    ICapabilityRegistry registry,
    AgentPlanLimits? limits = null) : IAgentPlanner
{
    private const int MaxInputBytes = 16_384;
    private const int MaxRequestBytes = 32_768;
    private const int MaxOutputBytes = 8_192;
    private const int MaxAttempts = 2;
    private const int MaxAttemptSeconds = 30;
    private const int MaxTaskSeconds = 60;

    private readonly AgentPlanLimits _limits = limits ?? new AgentPlanLimits();

    public async Task<AgentPlanProposalResult> ProposeAsync(
        string goal,
        string requestId,
        DateTimeOffset taskDeadlineUtc,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(goal) || ContainsInvalidUnicode(goal))
        {
            return new AgentPlanProposalResult(null,
                new IpcError("invalid_request", "Goal must be non-empty valid text."), 0);
        }

        if (Encoding.UTF8.GetByteCount(goal) > MaxInputBytes)
        {
            return new AgentPlanProposalResult(null,
                new IpcError("request_too_large", "Goal exceeded the input byte limit."), 0);
        }

        var schema = BuildSchema();
        var messages = new List<ModelMessage>
        {
            new("system", schema),
            new("user", goal, "untrusted")
        };

        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(
            new { messages, outputSchema = schema }, ContractJson.Options);
        if (requestBytes.Length > MaxRequestBytes)
        {
            return new AgentPlanProposalResult(null,
                new IpcError("request_too_large", "Planning request exceeded its byte limit."), 0);
        }

        var absoluteDeadline = Min(taskDeadlineUtc, DateTimeOffset.UtcNow.AddSeconds(MaxTaskSeconds));
        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= absoluteDeadline)
            {
                return new AgentPlanProposalResult(null,
                    new IpcError("provider_timeout", "Planning task exceeded its deadline.", true), attempt - 1);
            }

            var attemptDeadline = Min(absoluteDeadline, DateTimeOffset.UtcNow.AddSeconds(MaxAttemptSeconds));
            var attemptRequestBytes = JsonSerializer.SerializeToUtf8Bytes(
                new { messages, outputSchema = schema }, ContractJson.Options);
            if (attemptRequestBytes.Length > MaxRequestBytes)
            {
                return new AgentPlanProposalResult(null,
                    new IpcError("request_too_large", "Planning request exceeded its byte limit."), attempt - 1);
            }

            var result = await provider.GenerateAsync(
                new ModelRequest(requestId, modelReference, messages, schema, MaxOutputBytes, attemptDeadline),
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                return new AgentPlanProposalResult(null,
                    result.Error ?? new IpcError("provider_error", "Model provider failed."), attempt);
            }

            var validation = result.Content is null or ""
                ? AgentPlanValidationResult.Failure("invalid_json", "Model returned no content.")
                : AgentPlanValidator.Validate(result.Content!, registry, _limits);
            if (validation.IsValid)
            {
                return new AgentPlanProposalResult(validation.Plan, null, attempt);
            }

            if (attempt == MaxAttempts)
            {
                return new AgentPlanProposalResult(null,
                    new IpcError(validation.ErrorCode ?? "model_output_invalid",
                        validation.ErrorMessage ?? "Model output could not be validated."), attempt);
            }

            if (result.Content is not null and not "")
            {
                messages.Add(new ModelMessage("assistant", result.Content!, "untrusted"));
            }

            messages.Add(new ModelMessage("user",
                "The previous response did not satisfy the action-plan contract " +
                $"({validation.ErrorCode}: {validation.ErrorMessage}). " +
                "Return one corrected JSON object only. Do not add commentary and do not claim approval.",
                "untrusted"));
        }

        return new AgentPlanProposalResult(null,
            new IpcError("model_output_invalid", "Model output could not be validated."), MaxAttempts);
    }

    private string BuildSchema()
    {
        var builder = new StringBuilder();
        builder.AppendLine("You are RIO's planning component. Return exactly one JSON object and nothing else.");
        builder.AppendLine("Schema version 1, kind \"action_plan\":");
        builder.AppendLine("""{"schemaVersion":1,"kind":"action_plan","summary":"...","steps":[{"stepId":"...","capabilityId":"...","arguments":{},"description":"...","dependsOn":[],"expectedOutcome":"..."}]}""");
        builder.AppendLine($"Rules: at most {_limits.MaxSteps} steps; unique stepId values; dependsOn may reference any stepId in this plan; no self-references, missing references or cycles; at most depth {_limits.MaxDepth}.");
        builder.AppendLine("Only these capability identifiers and argument fields are allowed. Never add approval, authorization or unknown fields.");
        foreach (var descriptor in registry.Descriptors.OrderBy(descriptor => descriptor.Id, StringComparer.Ordinal))
        {
            builder.Append("- ").Append(descriptor.Id)
                .Append(" (v").Append(descriptor.Version).Append(", risk ").Append(descriptor.Risk).Append("): ")
                .Append(descriptor.Description).Append(" Arguments: ");
            var arguments = descriptor.Arguments.Select(argument =>
                $"{argument.Name}:{argument.Kind}{(argument.Required ? "" : "?")}").ToArray();
            builder.AppendLine(arguments.Length == 0 ? "none" : string.Join(", ", arguments));
        }

        builder.AppendLine("Return one plan that addresses the user's goal. The runtime, not the model, decides whether an action is permitted.");
        return builder.ToString();
    }

    private static bool ContainsInvalidUnicode(string value)
    {
        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(value);
            return false;
        }
        catch (EncoderFallbackException)
        {
            return true;
        }
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) =>
        left < right ? left : right;
}
