using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Xunit;

namespace Rio.Agent.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class PlanValidationTests
{
    private static readonly ICapabilityRegistry Registry = SandboxCapabilityPack.CreateRegistry();

    [Fact]
    public void ValidPredefinedPlanParses()
    {
        var validation = AgentPlanValidator.Validate(
            Plans.Build(
                new StepSpec("s1", "workspace.list", new { path = "/sandbox" }),
                new StepSpec("s2", "workspace.read", new { path = "/sandbox/notes.txt" }, ["s1"])),
            Registry);

        Assert.True(validation.IsValid, validation.ErrorMessage);
        Assert.Equal(2, validation.Plan!.Steps.Count);
        Assert.Equal(["s1"], validation.Plan.Steps[1].DependsOn);
    }

    [Theory]
    [InlineData("exec.shell", "unsupported_capability")]
    [InlineData("filesystem.read", "unsupported_capability")]
    public void UnregisteredCapabilityIsRejected(string capabilityId, string expectedCode)
    {
        var json = Plans.Build(new StepSpec("s1", capabilityId, new { path = "/sandbox/notes.txt" }));
        AssertInvalid(json, expectedCode);
    }

    [Fact]
    public void MissingRequiredArgumentIsRejected()
    {
        var json = Plans.Build(new StepSpec("s1", "workspace.read", new { }));
        AssertInvalid(json, "invalid_arguments");
    }

    [Fact]
    public void ExtraAuthorizationFieldIsRejected()
    {
        var json = Plans.Build(new StepSpec("s1", "workspace.read",
            new { path = "/sandbox/notes.txt", approved = true }));
        AssertInvalid(json, "invalid_arguments");
    }

    [Fact]
    public void ArgumentOutsideSandboxScopeIsRejected()
    {
        var json = Plans.Build(new StepSpec("s1", "workspace.read",
            new { path = "/sandbox/../windows/system32/config" }));
        AssertInvalid(json, "invalid_arguments");
    }

    [Fact]
    public void DuplicateStepIdentifierIsRejected()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }),
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/b.txt" }));
        AssertInvalid(json, "duplicate_step_id");
    }

    [Fact]
    public void IdenticalStepIsRejected()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/a.txt" }));
        AssertInvalid(json, "duplicate_step");
    }

    [Fact]
    public void MissingDependencyIsRejected()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }, ["s9"]));
        AssertInvalid(json, "missing_dependency");
    }

    [Fact]
    public void SelfDependencyIsRejected()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }, ["s1"]));
        AssertInvalid(json, "missing_dependency");
    }

    [Fact]
    public void DependencyCycleIsRejected()
    {
        var json = Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }, ["s2"]),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/b.txt" }, ["s1"]));
        AssertInvalid(json, "dependency_cycle");
    }

    [Fact]
    public void TooManyStepsIsRejected()
    {
        var steps = Enumerable.Range(1, 9)
            .Select(index => new StepSpec($"s{index}", "workspace.list", new { path = "/sandbox" }))
            .ToArray();
        AssertInvalid(Plans.Build(steps), "too_many_steps");
    }

    [Fact]
    public void TooDeepPlanIsRejected()
    {
        var steps = Enumerable.Range(1, 6)
            .Select(index => new StepSpec(
                $"s{index}",
                "workspace.read",
                new { path = $"/sandbox/{index}.txt" },
                index == 1 ? [] : [$"s{index - 1}"]))
            .ToArray();
        AssertInvalid(Plans.Build(steps), "plan_too_deep");
    }

    [Fact]
    public void OversizedPlanIsRejectedBeforeParsing()
    {
        var content = new string('x', 1_500);
        var steps = Enumerable.Range(1, 8)
            .Select(index => new StepSpec(
                $"s{index}", "workspace.write", new { path = $"/sandbox/{index}.txt", content }))
            .ToArray();
        AssertInvalid(Plans.Build(steps), "plan_too_large");
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"kind":"action_plan","summary":"x","steps":[]}""", "invalid_plan")]
    [InlineData("""{"schemaVersion":2,"kind":"action_plan","summary":"x","steps":[{"stepId":"s1","capabilityId":"workspace.list","arguments":{"path":"/sandbox"},"description":"d","dependsOn":[],"expectedOutcome":"e"}]}""", "invalid_plan")]
    [InlineData("""{"schemaVersion":1,"kind":"plan_proposal","summary":"x","steps":[{"stepId":"s1","capabilityId":"workspace.list","arguments":{"path":"/sandbox"},"description":"d","dependsOn":[],"expectedOutcome":"e"}]}""", "invalid_plan")]
    [InlineData("""{"schemaVersion":1,"kind":"action_plan","summary":"x","steps":[{"stepId":"bad id","capabilityId":"workspace.list","arguments":{"path":"/sandbox"},"description":"d","dependsOn":[],"expectedOutcome":"e"}]}""", "invalid_plan")]
    [InlineData("""{"schemaVersion":1,"kind":"action_plan","summary":"x","steps":[{"stepId":"s1","capabilityId":"workspace.list","arguments":{"path":"/sandbox"},"description":"","dependsOn":[],"expectedOutcome":"e"}]}""", "invalid_plan")]
    [InlineData("not json", "invalid_json")]
    public void StructuralViolationsAreRejected(string json, string expectedCode) =>
        AssertInvalid(json, expectedCode);

    [Fact]
    public void InvalidUnicodeIsRejectedWithoutThrowing()
    {
        var json = "{\"schemaVersion\":1,\"kind\":\"action_plan\",\"summary\":\"\uD800\",\"steps\":[]}";
        AssertInvalid(json, "invalid_plan");
    }

    private static void AssertInvalid(string json, string expectedCode)
    {
        var validation = AgentPlanValidator.Validate(json, Registry);
        Assert.False(validation.IsValid);
        Assert.Equal(expectedCode, validation.ErrorCode);
    }
}
