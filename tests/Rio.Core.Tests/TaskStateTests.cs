using System.Text;
using System.Text.Json;
using Rio.Core;
using Xunit;

namespace Rio.Core.Tests;

public sealed class TaskStateTests
{
    [Fact]
    public void QueuedTaskMayRunOrCancel()
    {
        Assert.True(TaskStateMachine.CanTransition(TaskState.Queued, TaskState.Running));
        Assert.True(TaskStateMachine.CanTransition(TaskState.Queued, TaskState.CancelRequested));
    }

    [Theory]
    [InlineData(TaskState.Succeeded, TaskState.Running)]
    [InlineData(TaskState.Failed, TaskState.Succeeded)]
    [InlineData(TaskState.Canceled, TaskState.Running)]
    [InlineData(TaskState.Interrupted, TaskState.Running)]
    public void InvalidTransitionIsRejected(TaskState from, TaskState to)
    {
        Assert.Throws<InvalidTaskTransitionException>(() => TaskStateMachine.EnsureTransition(from, to));
    }

    [Fact]
    public void AwaitingApprovalTransitionsMatchTheLockedMatrix()
    {
        Assert.True(TaskStateMachine.CanTransition(TaskState.Running, TaskState.AwaitingApproval));
        Assert.True(TaskStateMachine.CanTransition(TaskState.AwaitingApproval, TaskState.Queued));
        Assert.True(TaskStateMachine.CanTransition(TaskState.AwaitingApproval, TaskState.Failed));
        Assert.True(TaskStateMachine.CanTransition(TaskState.AwaitingApproval, TaskState.Canceled));
        Assert.True(TaskStateMachine.CanTransition(TaskState.AwaitingApproval, TaskState.Interrupted));
        Assert.False(TaskStateMachine.CanTransition(TaskState.AwaitingApproval, TaskState.Running));
        Assert.False(TaskStateMachine.IsTerminal(TaskState.AwaitingApproval));
        Assert.True(TaskStateMachine.CanTransition(TaskState.Interrupted, TaskState.Queued));
    }

    [Fact]
    public void ClockAndIdAbstractionsAreDeterministicWhenInjected()
    {
        var instant = new DateTimeOffset(2026, 12, 12, 10, 30, 0, TimeSpan.Zero);
        var clock = new FixedClock(instant);
        Assert.Equal(instant, clock.UtcNow);

        var ids = new IncrementingIdGenerator("test");
        Assert.Equal("test-000001", ids.NewId());
        Assert.Equal("test-000002", ids.NewId());
        Assert.NotEqual(GuidIdGenerator.Instance.NewId(), GuidIdGenerator.Instance.NewId());
    }

    [Fact]
    public void InputLimitUsesUtf8Bytes()
    {
        var exactlyAtLimit = new string('a', ReasoningLimits.MaxInputBytes);
        ReasoningLimits.ValidateInput(exactlyAtLimit);
        var overLimit = new string('a', ReasoningLimits.MaxInputBytes - 1) + "💡";
        Assert.Throws<ArgumentException>(() => ReasoningLimits.ValidateInput(overLimit));
    }

    [Fact]
    public void DuplicateStepIdsAndCyclesAreRejected()
    {
        const string duplicate = """{"schemaVersion":1,"kind":"plan_proposal","summary":"Plan","steps":[{"stepId":"a","description":"A","dependsOn":[],"expectedOutcome":"A"},{"stepId":"a","description":"B","dependsOn":[],"expectedOutcome":"B"}]}""";
        const string cycle = """{"schemaVersion":1,"kind":"plan_proposal","summary":"Plan","steps":[{"stepId":"a","description":"A","dependsOn":["b"],"expectedOutcome":"A"},{"stepId":"b","description":"B","dependsOn":["a"],"expectedOutcome":"B"}]}""";
        Assert.False(ReasoningResponseValidator.TryParse(duplicate, out _, out _));
        Assert.False(ReasoningResponseValidator.TryParse(cycle, out _, out _));
    }

    [Fact]
    public void UnknownFieldsAndOversizedOutputAreRejected()
    {
        const string unknown = """{"schemaVersion":1,"kind":"clarification","summary":"Need details","questions":["Which?"],"tool":"run"}""";
        Assert.False(ReasoningResponseValidator.TryParse(unknown, out _, out _));
        Assert.False(ReasoningResponseValidator.TryParse(new string('x', ReasoningLimits.MaxOutputBytes + 1), out _, out _));
    }

    [Fact]
    public void QuestionAndTextFieldUpperBoundsAreEnforced()
    {
        var bounded = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "clarification",
            summary = new string('s', ReasoningLimits.MaxTextFieldBytes),
            questions = Enumerable.Repeat(new string('q', ReasoningLimits.MaxTextFieldBytes), ReasoningLimits.MaxQuestions)
        });
        Assert.True(ReasoningResponseValidator.TryParse(bounded, out _, out _));

        var tooMany = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "clarification",
            summary = "Need details",
            questions = Enumerable.Repeat("Question?", ReasoningLimits.MaxQuestions + 1)
        });
        Assert.False(ReasoningResponseValidator.TryParse(tooMany, out _, out _));

        var tooLong = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "clarification",
            summary = new string('s', ReasoningLimits.MaxTextFieldBytes + 1),
            questions = new[] { "Question?" }
        });
        Assert.False(ReasoningResponseValidator.TryParse(tooLong, out _, out _));
    }

    [Fact]
    public void StepCountDependencyAndStructuredOutputByteBoundsAreEnforced()
    {
        static object[] Steps(int count, int fieldLength) =>
            Enumerable.Range(0, count).Select(index => (object)new
            {
                stepId = $"step-{index}",
                description = new string('d', fieldLength),
                dependsOn = Array.Empty<string>(),
                expectedOutcome = new string('e', fieldLength)
            }).ToArray();

        var maximumSteps = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "plan_proposal",
            summary = "Plan",
            steps = Steps(ReasoningLimits.MaxSteps, 16)
        });
        Assert.True(ReasoningResponseValidator.TryParse(maximumSteps, out _, out _));

        var tooManySteps = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "plan_proposal",
            summary = "Plan",
            steps = Steps(ReasoningLimits.MaxSteps + 1, 16)
        });
        Assert.False(ReasoningResponseValidator.TryParse(tooManySteps, out _, out _));

        var unknownDependency = """{"schemaVersion":1,"kind":"plan_proposal","summary":"Plan","steps":[{"stepId":"a","description":"A","dependsOn":["missing"],"expectedOutcome":"A"}]}""";
        Assert.False(ReasoningResponseValidator.TryParse(unknownDependency, out _, out _));

        var oversizedStructuredOutput = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "plan_proposal",
            summary = new string('s', 1_024),
            steps = Steps(4, 1_024)
        });
        Assert.True(Encoding.UTF8.GetByteCount(oversizedStructuredOutput) > ReasoningLimits.MaxOutputBytes);
        Assert.False(ReasoningResponseValidator.TryParse(oversizedStructuredOutput, out _, out _));
    }
}
