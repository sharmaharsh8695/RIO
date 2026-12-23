using System.Text.Json;

namespace Rio.Agent;

public sealed record AgentPlanStep(
    string StepId,
    string CapabilityId,
    JsonElement Arguments,
    string Description,
    List<string> DependsOn,
    string ExpectedOutcome);

public sealed record AgentPlan(string Summary, List<AgentPlanStep> Steps);

public sealed record AgentPlanLimits
{
    public int MaxPlanBytes { get; init; } = 8_192;
    public int MaxSteps { get; init; } = 8;
    public int MaxDepth { get; init; } = 5;
    public int MaxTextFieldBytes { get; init; } = 1_024;
    public int MaxArgumentsBytes { get; init; } = 2_048;
    public int MaxDependencies { get; init; } = 8;
    public int MaxStepIdLength { get; init; } = 64;
}

public sealed record AgentPlanValidationResult(
    bool IsValid,
    AgentPlan? Plan,
    string? ErrorCode,
    string? ErrorMessage)
{
    public static AgentPlanValidationResult Success(AgentPlan plan) =>
        new(true, plan, null, null);

    public static AgentPlanValidationResult Failure(string code, string message) =>
        new(false, null, code, message);
}
