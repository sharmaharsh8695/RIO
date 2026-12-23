using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;
using Xunit;

namespace Rio.Agent.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class PlannerTests
{
    private static readonly ICapabilityRegistry Registry = SandboxCapabilityPack.CreateRegistry();

    [Fact]
    public async Task PredefinedValidResponseBecomesAnExecutablePlan()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.list", new { path = "/sandbox" }),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/notes.txt" }, ["s1"]));
        var provider = new ScriptedProvider(ModelGeneration.Success(json));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Summarize the sandbox notes.", "request-1",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(result.Error);
        Assert.NotNull(result.Plan);
        Assert.Equal(2, result.Plan!.Steps.Count);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task InvalidOutputReceivesExactlyOneRepairAttempt()
    {
        var provider = new ScriptedProvider(
            ModelGeneration.Success("{}"),
            ModelGeneration.Success("{}"));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Plan something.", "request-2",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(result.Plan);
        Assert.Equal("invalid_plan", result.Error?.Code);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task ProviderFailureIsNotRetried()
    {
        var provider = new ScriptedProvider(
            ModelGeneration.Failure("provider_unavailable", "Unavailable.", true));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Plan something.", "request-3",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Equal("provider_unavailable", result.Error?.Code);
        Assert.Equal(1, provider.CallCount);
    }

    [Fact]
    public async Task UnknownCapabilityIsRejectedAsAModelLimitation()
    {
        var json = Plans.Build(new StepSpec("s1", "exec.shell", new { command = "whoami" }));
        var provider = new ScriptedProvider(ModelGeneration.Success(json), ModelGeneration.Success(json));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Run a command.", "request-4",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(result.Plan);
        Assert.Equal("unsupported_capability", result.Error?.Code);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task ModelCannotSelfAuthorizeThroughAnExtraField()
    {
        var json = Plans.Build(new StepSpec("s1", "workspace.read",
            new { path = "/sandbox/notes.txt", approved = true }));
        var provider = new ScriptedProvider(ModelGeneration.Success(json), ModelGeneration.Success(json));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Read the notes.", "request-5",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(result.Plan);
        Assert.Equal("invalid_arguments", result.Error?.Code);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task EmptySuccessfulContentIsRejectedWithoutThrowing()
    {
        var provider = new ScriptedProvider(
            ModelGeneration.Success(""),
            ModelGeneration.Success(""));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            "Plan something.", "request-empty",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Null(result.Plan);
        Assert.Equal("invalid_json", result.Error?.Code);
        Assert.Equal(2, provider.CallCount);
    }

    [Fact]
    public async Task OversizedGoalIsRejectedBeforeProviderCall()
    {
        var provider = new ScriptedProvider(ModelGeneration.Success("{}"));
        var planner = new ModelAgentPlanner(provider, "test-model", Registry);

        var result = await planner.ProposeAsync(
            new string('x', 17_000), "request-6",
            DateTimeOffset.UtcNow.AddSeconds(30), CancellationToken.None);

        Assert.Equal("request_too_large", result.Error?.Code);
        Assert.Equal(0, provider.CallCount);
    }
}
