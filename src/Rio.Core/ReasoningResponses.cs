using System.Text;
using System.Text.Json;
using Rio.Contracts;

namespace Rio.Core;

public abstract record ReasoningResponse(string Summary)
{
    public abstract string Kind { get; }
}

public sealed record ClarificationResponse(string Summary, IReadOnlyList<string> Questions)
    : ReasoningResponse(Summary)
{
    public override string Kind => "clarification";
}

public sealed record PlanStep(string StepId, string Description, IReadOnlyList<string> DependsOn, string ExpectedOutcome);

public sealed record PlanProposalResponse(string Summary, IReadOnlyList<PlanStep> Steps)
    : ReasoningResponse(Summary)
{
    public override string Kind => "plan_proposal";
}

public static class ReasoningLimits
{
    public const int MaxInputBytes = 16_384;
    public const int MaxRequestBytes = 32_768;
    public const int MaxOutputBytes = 8_192;
    public const int MaxTextFieldBytes = 1_024;
    public const int MaxQuestions = 5;
    public const int MaxSteps = 8;
    public const int MaxAttemptSeconds = 30;
    public const int MaxTaskSeconds = 60;
    public const int MaxAttempts = 2;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static int GetStrictUtf8ByteCount(string value)
    {
        try
        {
            return StrictUtf8.GetByteCount(value);
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("Text contains invalid Unicode.", nameof(value), exception);
        }
    }

    public static void ValidateInput(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Text must not be empty.", nameof(text));
        }

        if (GetStrictUtf8ByteCount(text) > MaxInputBytes)
        {
            throw new ArgumentException($"Text exceeds the {MaxInputBytes}-byte UTF-8 limit.", nameof(text));
        }
    }
}

public static class ReasoningResponseValidator
{
    private static readonly HashSet<string> ClarificationFields =
        ["schemaVersion", "kind", "summary", "questions"];
    private static readonly HashSet<string> PlanFields =
        ["schemaVersion", "kind", "summary", "steps"];
    private static readonly HashSet<string> StepFields =
        ["stepId", "description", "dependsOn", "expectedOutcome"];

    public static bool TryParse(string json, out ReasoningResponse? response, out string error)
    {
        response = null;
        error = "The model response did not match an allowed response.";

        if (ReasoningLimits.GetStrictUtf8ByteCount(json) > ReasoningLimits.MaxOutputBytes)
        {
            error = "Model output exceeded the UTF-8 byte limit.";
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schemaVersion", out var schema) ||
                schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var schemaVersion) ||
                schemaVersion != 1 ||
                !root.TryGetProperty("kind", out var kindElement) ||
                kindElement.ValueKind != JsonValueKind.String)
            {
                error = "Model output has an invalid schema version or response kind.";
                return false;
            }

            var kind = kindElement.GetString();
            if (kind == "clarification" && ValidateClarification(root, out response, out error))
            {
                return true;
            }

            if (kind == "plan_proposal" && ValidatePlan(root, out response, out error))
            {
                return true;
            }

            return false;
        }
        catch (JsonException)
        {
            error = "Model output was not valid JSON.";
            return false;
        }
        catch (ArgumentException exception)
        {
            error = exception.Message;
            return false;
        }
    }

    private static bool ValidateClarification(JsonElement root, out ReasoningResponse? response, out string error)
    {
        response = null;
        error = "Clarification response was invalid.";
        if (!HasOnlyFields(root, ClarificationFields) ||
            !TryText(root, "summary", out var summary) ||
            !root.TryGetProperty("questions", out var questionsElement) ||
            questionsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var questions = new List<string>();
        foreach (var element in questionsElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String || !IsBoundedText(element.GetString(), out var value))
            {
                return false;
            }

            questions.Add(value);
            if (questions.Count > ReasoningLimits.MaxQuestions)
            {
                error = "Clarification response contains too many questions.";
                return false;
            }
        }

        if (questions.Count == 0)
        {
            return false;
        }

        response = new ClarificationResponse(summary, questions);
        error = string.Empty;
        return true;
    }

    private static bool ValidatePlan(JsonElement root, out ReasoningResponse? response, out string error)
    {
        response = null;
        error = "Plan proposal was invalid.";
        if (!HasOnlyFields(root, PlanFields) ||
            !TryText(root, "summary", out var summary) ||
            !root.TryGetProperty("steps", out var stepsElement) ||
            stepsElement.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        var steps = new List<PlanStep>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in stepsElement.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object ||
                !HasOnlyFields(element, StepFields) ||
                !TryText(element, "stepId", out var id) ||
                !TryText(element, "description", out var description) ||
                !TryText(element, "expectedOutcome", out var expected) ||
                !element.TryGetProperty("dependsOn", out var dependenciesElement) ||
                dependenciesElement.ValueKind != JsonValueKind.Array ||
                !ids.Add(id))
            {
                error = "Plan proposal contains an invalid or duplicate step.";
                return false;
            }

            var dependencies = new List<string>();
            foreach (var dependency in dependenciesElement.EnumerateArray())
            {
                if (dependency.ValueKind != JsonValueKind.String ||
                    !IsBoundedText(dependency.GetString(), out var dependencyId))
                {
                    return false;
                }

                dependencies.Add(dependencyId);
            }

            steps.Add(new PlanStep(id, description, dependencies, expected));
            if (steps.Count > ReasoningLimits.MaxSteps)
            {
                error = "Plan proposal contains too many steps.";
                return false;
            }
        }

        if (steps.Count == 0 || HasInvalidDependenciesOrCycle(steps))
        {
            error = "Plan proposal contains invalid dependencies or a dependency cycle.";
            return false;
        }

        response = new PlanProposalResponse(summary, steps);
        error = string.Empty;
        return true;
    }

    private static bool HasOnlyFields(JsonElement element, HashSet<string> allowed)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!allowed.Contains(property.Name) || !seen.Add(property.Name))
            {
                return false;
            }
        }

        return allowed.All(seen.Contains);
    }

    private static bool TryText(JsonElement element, string property, out string value)
    {
        value = string.Empty;
        return element.TryGetProperty(property, out var text) &&
            text.ValueKind == JsonValueKind.String &&
            IsBoundedText(text.GetString(), out value);
    }

    private static bool IsBoundedText(string? candidate, out string value)
    {
        value = candidate ?? string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return ReasoningLimits.GetStrictUtf8ByteCount(value) <= ReasoningLimits.MaxTextFieldBytes;
    }

    private static bool HasInvalidDependenciesOrCycle(IReadOnlyList<PlanStep> steps)
    {
        var map = steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);
        if (steps.Any(step => step.DependsOn.Any(id => !map.ContainsKey(id) || id == step.StepId)))
        {
            return true;
        }

        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        bool Visit(string id)
        {
            if (visiting.Contains(id))
            {
                return true;
            }

            if (!visited.Add(id))
            {
                return false;
            }

            visiting.Add(id);
            foreach (var dependency in map[id].DependsOn)
            {
                if (Visit(dependency))
                {
                    return true;
                }
            }

            visiting.Remove(id);
            return false;
        }

        return map.Keys.Any(Visit);
    }
}

public sealed class ReasoningService(IModelProvider provider, string modelReference)
{
    private const string ResponseSchema = """
        Return exactly one JSON object using schemaVersion 1.
        Clarification: {"schemaVersion":1,"kind":"clarification","summary":"...","questions":["..."]}
        Plan: {"schemaVersion":1,"kind":"plan_proposal","summary":"...","steps":[{"stepId":"...","description":"...","dependsOn":[],"expectedOutcome":"..."}]}
        A plan is informational only. Never return executable code or tool calls.
        """;

    public async Task<(ReasoningResponse? Response, IpcError? Error)> ProposeAsync(
        string text,
        string requestId,
        DateTimeOffset taskDeadlineUtc,
        CancellationToken cancellationToken)
    {
        ReasoningLimits.ValidateInput(text);
        var messages = new List<ModelMessage>
        {
            new("system", ResponseSchema),
            new("user", text, "untrusted")
        };

        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(
            new { messages, outputSchema = ResponseSchema }, ContractJson.Options);
        if (requestBytes.Length > ReasoningLimits.MaxRequestBytes)
        {
            return (null, new IpcError("request_too_large", "Model request exceeded its UTF-8 byte limit."));
        }

        var absoluteDeadline = Min(taskDeadlineUtc, DateTimeOffset.UtcNow.AddSeconds(ReasoningLimits.MaxTaskSeconds));
        for (var attempt = 1; attempt <= ReasoningLimits.MaxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DateTimeOffset.UtcNow >= absoluteDeadline)
            {
                return (null, new IpcError("provider_timeout", "Reasoning task exceeded its deadline.", true));
            }

            var attemptDeadline = Min(absoluteDeadline, DateTimeOffset.UtcNow.AddSeconds(ReasoningLimits.MaxAttemptSeconds));
            var result = await provider.GenerateAsync(
                new ModelRequest(requestId, modelReference, messages, ResponseSchema,
                    ReasoningLimits.MaxOutputBytes, attemptDeadline),
                cancellationToken).ConfigureAwait(false);

            if (!result.IsSuccess)
            {
                return (null, result.Error ?? new IpcError("provider_error", "Model provider failed."));
            }

            if (ReasoningResponseValidator.TryParse(result.Content!, out var response, out var validationError))
            {
                return (response, null);
            }

            if (attempt == ReasoningLimits.MaxAttempts)
            {
                return (null, new IpcError("model_output_invalid", validationError));
            }

            messages.Add(new ModelMessage("assistant", result.Content!, "untrusted"));
            messages.Add(new ModelMessage("user",
                $"The previous response was invalid ({validationError}). Return one corrected JSON object matching the response schema. Do not add another reasoning step.",
                "trusted"));
        }

        return (null, new IpcError("model_output_invalid", "Model output could not be validated."));
    }

    private static DateTimeOffset Min(DateTimeOffset left, DateTimeOffset right) => left < right ? left : right;
}
