using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Xunit;

namespace Rio.Agent.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class ExecutionTests
{
    [Fact]
    public async Task ValidPlanExecutesInDependencyOrderAndVerifies()
    {
        var store = new InMemoryAgentExecutionStore();
        var list = new StubAdapter("workspace.list", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var read = new StubAdapter("workspace.read", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var write = new StubAdapter("workspace.write", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(
            store,
            new CapabilityAdapterRegistry([list, read, write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.list", new { path = "/sandbox" }),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/notes.txt" }, ["s1"]),
            new StepSpec("s3", "workspace.write", new { path = "/sandbox/out.txt", content = "hello" }, ["s2"])));

        var result = await orchestrator.ExecuteAsync("task-1", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Succeeded, result.State);
        Assert.Null(result.Error);
        Assert.Equal(["s1", "s2", "s3"], result.Report.Completed);
        Assert.Empty(result.Report.Failed);
        Assert.Empty(result.Report.Pending);
        Assert.Equal(["s1", "s2", "s3"],
            new[] { list, read, write }.SelectMany(adapter => adapter.Invocations).Select(call => call.StepId));
        Assert.Equal(AgentStepStatus.Verified,
            (await store.LoadAsync("task-1", CancellationToken.None))!.Steps.Single(step => step.StepId == "s3").Status);
    }

    [Fact]
    public async Task PrivilegedActionIsDeniedByDefaultEvenWithApproval()
    {
        var store = new InMemoryAgentExecutionStore();
        var delete = new StubAdapter("workspace.delete", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var approval = new StubApprovalGate(ApprovalAvailability.Approved);
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([delete]), approvalGate: approval);

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.delete", new { path = "/sandbox/notes.txt" })));
        var result = await orchestrator.ExecuteAsync("task-2", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Denied, result.State);
        Assert.Equal("action_denied", result.Error?.Code);
        Assert.Equal(0, delete.CallCount);
        Assert.Equal(0, approval.Calls);
    }

    [Fact]
    public async Task PrivilegedActionAwaitsApprovalWhenPolicyAllowsIt()
    {
        var store = new InMemoryAgentExecutionStore();
        var delete = new StubAdapter("workspace.delete", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var approval = new StubApprovalGate(ApprovalAvailability.NotProvided);
        var orchestrator = TestOrchestrator.Create(
            store,
            new CapabilityAdapterRegistry([delete]),
            policy: new DeterministicPolicyEvaluator(new AgentPolicyOptions { AllowPrivilegedDestructive = true }),
            approvalGate: approval);

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.delete", new { path = "/sandbox/notes.txt" })));
        var result = await orchestrator.ExecuteAsync("task-3", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.AwaitingApproval, result.State);
        Assert.Equal("approval_required", result.Error?.Code);
        Assert.Equal(["s1"], result.Report.AwaitingApproval);
        Assert.Equal(0, delete.CallCount);
        Assert.Equal(1, approval.Calls);
    }

    [Fact]
    public async Task ApprovedPrivilegedActionExecutesOnceAndVerifies()
    {
        var store = new InMemoryAgentExecutionStore();
        var delete = new StubAdapter("workspace.delete", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var approval = new StubApprovalGate(ApprovalAvailability.Approved);
        var orchestrator = TestOrchestrator.Create(
            store,
            new CapabilityAdapterRegistry([delete]),
            new VerifierRegistry([new StubVerifier("workspace.delete", VerificationResult.Verified())]),
            new DeterministicPolicyEvaluator(new AgentPolicyOptions { AllowPrivilegedDestructive = true }),
            approval);

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.delete", new { path = "/sandbox/notes.txt" })));
        var result = await orchestrator.ExecuteAsync("task-4", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Succeeded, result.State);
        Assert.Equal(1, delete.CallCount);
        Assert.Equal(1, approval.Calls);
        Assert.Equal("Verified", result.Report.Steps.Single().Status);
    }

    [Fact]
    public async Task DeniedApprovalPreventsExecution()
    {
        var store = new InMemoryAgentExecutionStore();
        var delete = new StubAdapter("workspace.delete", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(
            store,
            new CapabilityAdapterRegistry([delete]),
            policy: new DeterministicPolicyEvaluator(new AgentPolicyOptions { AllowPrivilegedDestructive = true }),
            approvalGate: new StubApprovalGate(ApprovalAvailability.Denied));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.delete", new { path = "/sandbox/notes.txt" })));
        var result = await orchestrator.ExecuteAsync("task-5", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Denied, result.State);
        Assert.Equal(0, delete.CallCount);
    }

    [Fact]
    public async Task RetryableReadOnlyFailureIsRetriedWithinBound()
    {
        var store = new InMemoryAgentExecutionStore();
        var calls = 0;
        var read = new StubAdapter("workspace.read", (_, _) =>
        {
            calls++;
            return Task.FromResult(calls == 1
                ? CapabilityExecutionResult.Failed("transient", "Temporary failure.", retryable: true)
                : TestOrchestrator.Succeeded());
        });
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([read]),
            options: new AgentExecutionOptions { MaxAttemptsPerStep = 2 });

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));
        var result = await orchestrator.ExecuteAsync("task-6", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Succeeded, result.State);
        Assert.Equal(2, read.CallCount);
        Assert.Equal(2, result.Report.Steps.Single().Attempts);
    }

    [Fact]
    public async Task SideEffectTimeoutIsNotRetriedAndBecomesOutcomeUnknown()
    {
        var store = new InMemoryAgentExecutionStore();
        var write = new StubAdapter("workspace.write", (_, _) =>
            Task.FromResult(CapabilityExecutionResult.TimedOut("adapter_timeout", "Timed out.")));
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));
        var result = await orchestrator.ExecuteAsync("task-7", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.OutcomeUnknown, result.State);
        Assert.Equal(1, write.CallCount);
        Assert.Equal("OutcomeUnknown", result.Report.Steps.Single().Status);
    }

    [Fact]
    public async Task VerificationFailureFailsTheStep()
    {
        var store = new InMemoryAgentExecutionStore();
        var write = new StubAdapter("workspace.write", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]),
            new VerifierRegistry([new StubVerifier("workspace.write",
                VerificationResult.Failed("content_mismatch", "Mismatch."))]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));
        var result = await orchestrator.ExecuteAsync("task-8", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Failed, result.State);
        Assert.Equal("VerificationFailed", result.Report.Steps.Single().Status);
        Assert.Equal(1, write.CallCount);
    }

    [Fact]
    public async Task MissingVerifierIsARuntimeDefectAndDoesNotExecuteTwice()
    {
        var store = new InMemoryAgentExecutionStore();
        var write = new StubAdapter("workspace.write", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(store, new CapabilityAdapterRegistry([write]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));
        var result = await orchestrator.ExecuteAsync("task-9", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Failed, result.State);
        Assert.Equal("verification_unavailable", result.Report.Steps.Single().ErrorCode);
        Assert.Equal(1, write.CallCount);
    }

    [Fact]
    public async Task StructuredReportListsCompletedFailedAndPendingSteps()
    {
        var store = new InMemoryAgentExecutionStore();
        var read = new StubAdapter("workspace.read", (invocation, _) =>
            Task.FromResult(invocation.StepId == "s1"
                ? TestOrchestrator.Succeeded()
                : CapabilityExecutionResult.Failed("not_found", "Missing.", retryable: false)));
        var write = new StubAdapter("workspace.write", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([read, write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/b.txt" }, ["s1"]),
            new StepSpec("s3", "workspace.write", new { path = "/sandbox/out.txt", content = "x" }, ["s2"])));
        var result = await orchestrator.ExecuteAsync("task-10", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Failed, result.State);
        Assert.Equal(["s1"], result.Report.Completed);
        Assert.Equal(["s2"], result.Report.Failed);
        Assert.Equal(["s3"], result.Report.Pending);
    }

    [Fact]
    public async Task CancellationStopsBeforeTheNextStep()
    {
        var store = new InMemoryAgentExecutionStore();
        using var cancellation = new CancellationTokenSource();
        var read = new StubAdapter("workspace.read", (invocation, _) =>
        {
            if (invocation.StepId == "s1")
            {
                cancellation.Cancel();
            }

            return Task.FromResult(TestOrchestrator.Succeeded());
        });
        var orchestrator = TestOrchestrator.Create(store, new CapabilityAdapterRegistry([read]));

        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" }),
            new StepSpec("s2", "workspace.read", new { path = "/sandbox/b.txt" }, ["s1"])));
        var result = await orchestrator.ExecuteAsync("task-11", plan, cancellation.Token);

        Assert.Equal(AgentRunState.Canceled, result.State);
        Assert.Equal(["s1"], result.Report.Completed);
        Assert.Equal(["s2"], result.Report.Pending);
        Assert.Equal(1, read.CallCount);
    }

    [Fact]
    public async Task CompletedStepsAreNotReexecutedAfterApprovalResume()
    {
        var store = new InMemoryAgentExecutionStore();
        var read = new StubAdapter("workspace.read", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var delete = new StubAdapter("workspace.delete", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var adapters = new CapabilityAdapterRegistry([read, delete]);
        var policy = new DeterministicPolicyEvaluator(new AgentPolicyOptions { AllowPrivilegedDestructive = true });

        var first = TestOrchestrator.Create(
            store, adapters,
            new VerifierRegistry([new StubVerifier("workspace.delete", VerificationResult.Verified())]),
            policy, new StubApprovalGate(ApprovalAvailability.NotProvided));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" }),
            new StepSpec("s2", "workspace.delete", new { path = "/sandbox/notes.txt" }, ["s1"])));
        var firstResult = await first.ExecuteAsync("task-12", plan, CancellationToken.None);
        Assert.Equal(AgentRunState.AwaitingApproval, firstResult.State);
        Assert.Equal(1, read.CallCount);
        Assert.Equal(0, delete.CallCount);

        var second = TestOrchestrator.Create(
            store, adapters,
            new VerifierRegistry([new StubVerifier("workspace.delete", VerificationResult.Verified())]),
            policy, new StubApprovalGate(ApprovalAvailability.Approved));
        var secondResult = await second.ExecuteAsync("task-12", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Succeeded, secondResult.State);
        Assert.Equal(1, read.CallCount);
        Assert.Equal(1, delete.CallCount);
    }

    [Fact]
    public async Task SideEffectingAdapterExceptionBecomesOutcomeUnknownWithoutRetry()
    {
        var store = new InMemoryAgentExecutionStore();
        var write = new StubAdapter("workspace.write", (_, _) =>
            throw new InvalidOperationException("Simulated adapter failure after a possible side effect."));
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));

        var result = await orchestrator.ExecuteAsync("task-13", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.OutcomeUnknown, result.State);
        Assert.Equal("outcome_unknown", result.Error?.Code);
        Assert.Equal(1, write.CallCount);

        var snapshot = await store.LoadAsync("task-13", CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(AgentRunState.OutcomeUnknown, snapshot.RunState);
        Assert.Equal(AgentStepStatus.OutcomeUnknown, snapshot.Steps.Single().Status);
        Assert.Contains(snapshot.Attempts, attempt => attempt.Status == AgentAttemptStatus.OutcomeUnknown);

        // A terminal uncertain side effect is never replayed.
        var resumed = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));
        var second = await resumed.ExecuteAsync("task-13", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.OutcomeUnknown, second.State);
        Assert.Equal(1, write.CallCount);
    }

    [Fact]
    public async Task ReadOnlyAdapterExceptionIsRetriedWithinBound()
    {
        var store = new InMemoryAgentExecutionStore();
        var calls = 0;
        var read = new StubAdapter("workspace.read", (_, _) =>
        {
            calls++;
            if (calls == 1)
            {
                throw new InvalidOperationException("Simulated transient read failure.");
            }

            return Task.FromResult(TestOrchestrator.Succeeded());
        });
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([read]),
            options: new AgentExecutionOptions { MaxAttemptsPerStep = 2 });
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));

        var result = await orchestrator.ExecuteAsync("task-14", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Succeeded, result.State);
        Assert.Equal(2, read.CallCount);
        var snapshot = await store.LoadAsync("task-14", CancellationToken.None);
        Assert.Equal(AgentStepStatus.Succeeded, snapshot!.Steps.Single().Status);
    }

    [Fact]
    public async Task ReadOnlyAdapterExceptionExhaustsRetriesAsFailureNotRunning()
    {
        var store = new InMemoryAgentExecutionStore();
        var read = new StubAdapter("workspace.read", (_, _) =>
            throw new InvalidOperationException("Simulated persistent read failure."));
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([read]),
            options: new AgentExecutionOptions { MaxAttemptsPerStep = 2 });
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));

        var result = await orchestrator.ExecuteAsync("task-14b", plan, CancellationToken.None);

        Assert.Equal(AgentRunState.Failed, result.State);
        Assert.Equal("adapter_exception", result.Report.Steps.Single().ErrorCode);
        Assert.Equal(2, read.CallCount);
        var snapshot = await store.LoadAsync("task-14b", CancellationToken.None);
        Assert.Equal(AgentStepStatus.Failed, snapshot!.Steps.Single().Status);
    }

    [Fact]
    public async Task VerificationCancellationAfterAdapterSuccessPreservesUncertainty()
    {
        var store = new InMemoryAgentExecutionStore();
        using var cancellation = new CancellationTokenSource();
        var write = new StubAdapter("workspace.write", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var verifier = new DelegateVerifier("workspace.write", (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]), new VerifierRegistry([verifier]));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));

        var result = await orchestrator.ExecuteAsync("task-verify-cancel", plan, cancellation.Token);

        Assert.Equal(AgentRunState.OutcomeUnknown, result.State);
        Assert.Equal("verification_interrupted", result.Report.Steps.Single().ErrorCode);
        Assert.Equal(1, write.CallCount);

        var snapshot = await store.LoadAsync("task-verify-cancel", CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(AgentRunState.OutcomeUnknown, snapshot.RunState);
        Assert.Equal(AgentStepStatus.OutcomeUnknown, snapshot.Steps.Single().Status);
        Assert.Contains(snapshot.Attempts, attempt => attempt.Status == AgentAttemptStatus.Completed);
    }

    [Fact]
    public async Task UserCancellationDuringSideEffectIsOutcomeUnknownNotCanceled()
    {
        var store = new InMemoryAgentExecutionStore();
        using var cancellation = new CancellationTokenSource();
        var write = new StubAdapter("workspace.write", (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        var orchestrator = TestOrchestrator.Create(
            store, new CapabilityAdapterRegistry([write]),
            new VerifierRegistry([new StubVerifier("workspace.write", VerificationResult.Verified())]));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.write", new { path = "/sandbox/out.txt", content = "x" })));

        var result = await orchestrator.ExecuteAsync("task-cancel-side", plan, cancellation.Token);

        Assert.Equal(AgentRunState.OutcomeUnknown, result.State);
        Assert.Equal("canceled_side_effect", result.Report.Steps.Single().ErrorCode);
        Assert.Equal(1, write.CallCount);
        var snapshot = await store.LoadAsync("task-cancel-side", CancellationToken.None);
        Assert.Equal(AgentRunState.OutcomeUnknown, snapshot!.RunState);
        Assert.Equal(AgentStepStatus.OutcomeUnknown, snapshot.Steps.Single().Status);
    }

    [Fact]
    public async Task CancellationAfterIntentPersistClosesTheAttemptAndDoesNotInvokeTheAdapter()
    {
        var inner = new InMemoryAgentExecutionStore();
        using var cancellation = new CancellationTokenSource();
        var store = new CancelingExecutionStore(inner, cancellation, "agent.step.intent");
        var read = new StubAdapter("workspace.read", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(store, new CapabilityAdapterRegistry([read]));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));

        var result = await orchestrator.ExecuteAsync("task-cancel-pre", plan, cancellation.Token);

        Assert.Equal(AgentRunState.Canceled, result.State);
        Assert.Equal(0, read.CallCount);

        var snapshot = await inner.LoadAsync("task-cancel-pre", CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(AgentRunState.Canceled, snapshot!.RunState);
        Assert.Equal(AgentStepStatus.Canceled, snapshot.Steps.Single().Status);

        // The intent written before the adapter call must be closed by a terminal attempt.
        var attemptNumber = snapshot.Attempts.Max(attempt => attempt.AttemptNumber);
        var latest = snapshot.Attempts.Where(attempt => attempt.AttemptNumber == attemptNumber).ToList();
        Assert.Contains(latest, attempt => attempt.Status == AgentAttemptStatus.Canceled);
        Assert.False(latest.All(attempt => attempt.Status == AgentAttemptStatus.Intent));
        Assert.Equal("canceled", latest.Single(attempt => attempt.Status == AgentAttemptStatus.Canceled).ErrorCode);
    }

    [Fact]
    public async Task CancellationDuringReadOnlyAdapterClosesTheAttemptAsCanceled()
    {
        var store = new InMemoryAgentExecutionStore();
        using var cancellation = new CancellationTokenSource();
        var read = new StubAdapter("workspace.read", (_, _) =>
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        });
        var orchestrator = TestOrchestrator.Create(store, new CapabilityAdapterRegistry([read]));
        var plan = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/notes.txt" })));

        var result = await orchestrator.ExecuteAsync("task-cancel-read", plan, cancellation.Token);

        Assert.Equal(AgentRunState.Canceled, result.State);
        Assert.Equal(1, read.CallCount);

        var snapshot = await store.LoadAsync("task-cancel-read", CancellationToken.None);
        Assert.NotNull(snapshot);
        Assert.Equal(AgentRunState.Canceled, snapshot!.RunState);
        Assert.Equal(AgentStepStatus.Canceled, snapshot.Steps.Single().Status);

        // A read-only cancellation is safe to report as canceled, but it must still resolve
        // the persisted intent rather than leaving it dangling.
        var attemptNumber = snapshot.Attempts.Max(attempt => attempt.AttemptNumber);
        var latest = snapshot.Attempts.Where(attempt => attempt.AttemptNumber == attemptNumber).ToList();
        Assert.Contains(latest, attempt => attempt.Status == AgentAttemptStatus.Canceled);
        Assert.False(latest.All(attempt => attempt.Status == AgentAttemptStatus.Intent));
        Assert.Equal("canceled", latest.Single(attempt => attempt.Status == AgentAttemptStatus.Canceled).ErrorCode);
    }

    [Fact]
    public async Task DifferentPlanForAnExistingTaskIsRejected()
    {
        var store = new InMemoryAgentExecutionStore();
        var read = new StubAdapter("workspace.read", (_, _) => Task.FromResult(TestOrchestrator.Succeeded()));
        var orchestrator = TestOrchestrator.Create(store, new CapabilityAdapterRegistry([read]));
        var first = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/a.txt" })));
        var second = Plans.Parse(Plans.Build(
            new StepSpec("s1", "workspace.read", new { path = "/sandbox/b.txt" })));

        await orchestrator.ExecuteAsync("task-15", first, CancellationToken.None);
        var result = await orchestrator.ExecuteAsync("task-15", second, CancellationToken.None);

        Assert.Equal(AgentRunState.Failed, result.State);
        Assert.Equal("plan_mismatch", result.Error?.Code);
    }
}
