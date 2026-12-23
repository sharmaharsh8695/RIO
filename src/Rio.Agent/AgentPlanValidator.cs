using System.Text;
using System.Text.Json;

namespace Rio.Agent;

/// <summary>
/// Strict validator for model-generated action plans. It is deliberately independent of
/// any specific model: the same contract is used for predefined responses in tests and for
/// live provider output.
/// </summary>
public static class AgentPlanValidator
{
    private static readonly HashSet<string> PlanFields =
        ["schemaVersion", "kind", "summary", "steps"];

    private static readonly HashSet<string> StepFields =
        ["stepId", "capabilityId", "arguments", "description", "dependsOn", "expectedOutcome"];

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static AgentPlanValidationResult Validate(
        string json,
        ICapabilityRegistry registry,
        AgentPlanLimits? limits = null)
    {
        limits ??= new AgentPlanLimits();
        int planBytes;
        try
        {
            planBytes = StrictUtf8.GetByteCount(json);
        }
        catch (EncoderFallbackException)
        {
            return AgentPlanValidationResult.Failure(
                "invalid_plan", "Action plan contained invalid Unicode.");
        }

        if (planBytes > limits.MaxPlanBytes)
        {
            return AgentPlanValidationResult.Failure(
                "plan_too_large", "Action plan exceeded the configured byte limit.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
        }
        catch (JsonException)
        {
            return AgentPlanValidationResult.Failure("invalid_json", "Action plan was not valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return AgentPlanValidationResult.Failure(
                    "invalid_plan", "Action plan must be a JSON object.");
            }

            if (!HasOnlyFields(root, PlanFields) ||
                !TryInt(root, "schemaVersion", out var schemaVersion) ||
                schemaVersion != 1 ||
                !TryText(root, "kind", limits.MaxTextFieldBytes, out var kind) ||
                kind != "action_plan" ||
                !TryText(root, "summary", limits.MaxTextFieldBytes, out var summary) ||
                !root.TryGetProperty("steps", out var stepsElement) ||
                stepsElement.ValueKind != JsonValueKind.Array)
            {
                return AgentPlanValidationResult.Failure(
                    "invalid_plan", "Action plan had an invalid schema, fields or summary.");
            }

            var stepElements = stepsElement.EnumerateArray().ToList();
            if (stepElements.Count == 0)
            {
                return AgentPlanValidationResult.Failure(
                    "invalid_plan", "Action plan must contain at least one step.");
            }

            if (stepElements.Count > limits.MaxSteps)
            {
                return AgentPlanValidationResult.Failure(
                    "too_many_steps", "Action plan contained too many steps.");
            }

            var steps = new List<AgentPlanStep>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in stepElements)
            {
                var parsed = ParseStep(element, registry, limits, ids, signatures);
                if (parsed.Error is not null)
                {
                    return AgentPlanValidationResult.Failure(parsed.Error.Value.Code, parsed.Error.Value.Message);
                }

                steps.Add(parsed.Step!);
            }

            if (HasMissingOrSelfDependency(steps))
            {
                return AgentPlanValidationResult.Failure(
                    "missing_dependency", "Action plan referenced a missing or self dependency.");
            }

            if (HasCycle(steps))
            {
                return AgentPlanValidationResult.Failure(
                    "dependency_cycle", "Action plan contained a dependency cycle.");
            }

            if (TryGetDepth(steps, out var depth) && depth > limits.MaxDepth)
            {
                return AgentPlanValidationResult.Failure(
                    "plan_too_deep", "Action plan exceeded the configured dependency depth.");
            }

            return AgentPlanValidationResult.Success(new AgentPlan(summary, steps));
        }
    }

    public static AgentPlanValidationResult Validate(
        AgentPlan plan,
        ICapabilityRegistry registry,
        AgentPlanLimits? limits = null)
    {
        limits ??= new AgentPlanLimits();
        if (plan.Steps.Count == 0)
        {
            return AgentPlanValidationResult.Failure(
                "invalid_plan", "Action plan must contain at least one step.");
        }

        if (plan.Steps.Count > limits.MaxSteps)
        {
            return AgentPlanValidationResult.Failure(
                "too_many_steps", "Action plan contained too many steps.");
        }

        if (string.IsNullOrWhiteSpace(plan.Summary) || plan.Summary.Length > limits.MaxTextFieldBytes)
        {
            return AgentPlanValidationResult.Failure(
                "invalid_plan", "Action plan summary was missing or exceeded the configured length.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in plan.Steps)
        {
            if (!CapabilityArgumentValidator.IsValidStepId(step.StepId, limits.MaxStepIdLength) ||
                !ids.Add(step.StepId))
            {
                return AgentPlanValidationResult.Failure(
                    "duplicate_step_id", "Action plan contained an invalid or duplicate step identifier.");
            }

            if (string.IsNullOrWhiteSpace(step.Description) ||
                step.Description.Length > limits.MaxTextFieldBytes ||
                string.IsNullOrWhiteSpace(step.ExpectedOutcome) ||
                step.ExpectedOutcome.Length > limits.MaxTextFieldBytes ||
                step.DependsOn.Count > limits.MaxDependencies ||
                step.DependsOn.Distinct(StringComparer.Ordinal).Count() != step.DependsOn.Count)
            {
                return AgentPlanValidationResult.Failure(
                    "invalid_plan", "Action plan contained an invalid step field.");
            }

            if (!registry.TryGet(step.CapabilityId, out var descriptor))
            {
                return AgentPlanValidationResult.Failure(
                    "unsupported_capability", $"Capability '{step.CapabilityId}' is not registered.");
            }

            if (!CapabilityArgumentValidator.TryValidate(descriptor, step.Arguments, limits, out var argumentError))
            {
                return AgentPlanValidationResult.Failure("invalid_arguments", argumentError);
            }

            if (!signatures.Add(AgentPlanHashing.HashStep(step.CapabilityId, step.Arguments)))
            {
                return AgentPlanValidationResult.Failure(
                    "duplicate_step", "Action plan contained an identical step more than once.");
            }
        }

        if (HasMissingOrSelfDependency(plan.Steps) || HasCycle(plan.Steps))
        {
            return AgentPlanValidationResult.Failure(
                "invalid_dependency", "Action plan contained an invalid dependency.");
        }

        if (TryGetDepth(plan.Steps, out var depth) && depth > limits.MaxDepth)
        {
            return AgentPlanValidationResult.Failure(
                "plan_too_deep", "Action plan exceeded the configured dependency depth.");
        }

        return AgentPlanValidationResult.Success(plan);
    }

    private static (AgentPlanStep? Step, (string Code, string Message)? Error) ParseStep(
        JsonElement element,
        ICapabilityRegistry registry,
        AgentPlanLimits limits,
        HashSet<string> ids,
        HashSet<string> signatures)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !HasOnlyFields(element, StepFields) ||
            !TryText(element, "stepId", limits.MaxStepIdLength, out var stepId) ||
            !CapabilityArgumentValidator.IsValidStepId(stepId, limits.MaxStepIdLength) ||
            !TryText(element, "capabilityId", limits.MaxTextFieldBytes, out var capabilityId) ||
            !TryText(element, "description", limits.MaxTextFieldBytes, out var description) ||
            !TryText(element, "expectedOutcome", limits.MaxTextFieldBytes, out var expectedOutcome) ||
            !element.TryGetProperty("arguments", out var argumentsElement) ||
            !element.TryGetProperty("dependsOn", out var dependenciesElement) ||
            dependenciesElement.ValueKind != JsonValueKind.Array)
        {
            return (null, ("invalid_plan", "Action plan contained an invalid step."));
        }

        if (!ids.Add(stepId))
        {
            return (null, ("duplicate_step_id", "Action plan contained a duplicate step identifier."));
        }

        var dependencies = new List<string>();
        foreach (var dependency in dependenciesElement.EnumerateArray())
        {
            if (dependency.ValueKind != JsonValueKind.String)
            {
                return (null, ("invalid_dependency", "Action plan contained a non-string dependency."));
            }

            var dependencyId = dependency.GetString() ?? string.Empty;
            if (!CapabilityArgumentValidator.IsValidStepId(dependencyId, limits.MaxStepIdLength))
            {
                return (null, ("invalid_dependency", "Action plan contained an invalid dependency identifier."));
            }

            dependencies.Add(dependencyId);
            if (dependencies.Count > limits.MaxDependencies ||
                dependencies.Distinct(StringComparer.Ordinal).Count() != dependencies.Count)
            {
                return (null, ("invalid_dependency", "Action plan contained duplicate or excessive dependencies."));
            }
        }

        if (!registry.TryGet(capabilityId, out var descriptor))
        {
            return (null, ("unsupported_capability", $"Capability '{capabilityId}' is not registered."));
        }

        if (!CapabilityArgumentValidator.TryValidate(descriptor, argumentsElement, limits, out var argumentError))
        {
            return (null, ("invalid_arguments", argumentError));
        }

        var arguments = argumentsElement.Clone();
        if (!signatures.Add(AgentPlanHashing.HashStep(capabilityId, arguments)))
        {
            return (null, ("duplicate_step", "Action plan contained an identical step more than once."));
        }

        return (new AgentPlanStep(stepId, capabilityId, arguments, description, dependencies, expectedOutcome), null);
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

    private static bool TryText(JsonElement element, string property, int maxLength, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(property, out var text) ||
            text.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = text.GetString() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value) && value.Length <= maxLength;
    }

    private static bool TryInt(JsonElement element, string property, out int value)
    {
        value = 0;
        return element.TryGetProperty(property, out var number) &&
            number.ValueKind == JsonValueKind.Number &&
            number.TryGetInt32(out value);
    }

    private static bool HasMissingOrSelfDependency(IReadOnlyList<AgentPlanStep> steps)
    {
        var ids = steps.Select(step => step.StepId).ToHashSet(StringComparer.Ordinal);
        return steps.Any(step => step.DependsOn.Any(dependency =>
            dependency == step.StepId || !ids.Contains(dependency)));
    }

    private static bool HasCycle(IReadOnlyList<AgentPlanStep> steps)
    {
        var map = steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);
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

    private static bool TryGetDepth(IReadOnlyList<AgentPlanStep> steps, out int depth)
    {
        var map = steps.ToDictionary(step => step.StepId, StringComparer.Ordinal);
        var memo = new Dictionary<string, int>(StringComparer.Ordinal);

        int Depth(string id)
        {
            if (memo.TryGetValue(id, out var cached))
            {
                return cached;
            }

            var value = 1;
            foreach (var dependency in map[id].DependsOn)
            {
                value = Math.Max(value, 1 + Depth(dependency));
            }

            memo[id] = value;
            return value;
        }

        depth = map.Count == 0 ? 0 : map.Keys.Max(Depth);
        return true;
    }
}
