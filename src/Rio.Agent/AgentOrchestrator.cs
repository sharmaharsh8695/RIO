using System.Text.Json;
using Rio.Contracts;

namespace Rio.Agent;

public interface IAgentOrchestrator
{
    Task<AgentExecutionResult> ExecuteAsync(
        string taskId,
        AgentPlan plan,
        CancellationToken cancellationToken);
}

/// <summary>
/// Deterministic agent execution engine. It validates the plan, enforces policy and
/// approval boundaries, persists intent before each side effect, executes bounded
/// capability adapters, verifies declared postconditions, and reports completed, failed
/// and pending steps. A model never authorizes an action here.
/// </summary>
public sealed class AgentOrchestrator(
    ICapabilityRegistry capabilities,
    ICapabilityAdapterRegistry adapters,
    IVerifierRegistry verifiers,
    IPolicyEvaluator policy,
    IApprovalGate approvalGate,
    IAgentExecutionStore store,
    AgentExecutionOptions options,
    IAgentClock clock) : IAgentOrchestrator
{
    public async Task<AgentExecutionResult> ExecuteAsync(
        string taskId,
        AgentPlan plan,
        CancellationToken cancellationToken)
    {
        var validation = AgentPlanValidator.Validate(plan, capabilities, options.Limits);
        if (!validation.IsValid)
        {
            return InvalidPlanResult(taskId, plan, validation);
        }

        var planHash = AgentPlanHashing.HashPlan(plan);
        var snapshot = await store.LoadAsync(taskId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            snapshot = new AgentRunSnapshot(
                plan,
                planHash,
                AgentRunState.Planned,
                plan.Steps.Select(step => new AgentStepState(step.StepId, AgentStepStatus.Pending, 0, null, null)).ToList(),
                []);
            await store.SavePlanAsync(taskId, plan, planHash, clock.UtcNow, cancellationToken).ConfigureAwait(false);
            snapshot = snapshot with { RunState = AgentRunState.Running };
            await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
        }
        else if (!string.Equals(snapshot.PlanHash, planHash, StringComparison.Ordinal))
        {
            return PlanMismatchResult(taskId, snapshot);
        }

        if (snapshot.RunState is AgentRunState.Succeeded or AgentRunState.Failed or
            AgentRunState.Denied or AgentRunState.Canceled or AgentRunState.OutcomeUnknown)
        {
            return BuildResult(taskId, snapshot, null);
        }

        var order = AgentPlanScheduler.Order(plan);
        var index = 0;
        while (index < order.Count)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                snapshot = snapshot with { RunState = AgentRunState.Canceled };
                await PersistAsync(taskId, snapshot, CancellationToken.None).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            var step = order[index];
            var state = GetStep(snapshot, step.StepId);
            if (state.Status is AgentStepStatus.Succeeded or AgentStepStatus.Verified)
            {
                index++;
                continue;
            }

            if (!capabilities.TryGet(step.CapabilityId, out var descriptor))
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Failed, ErrorCode = "unsupported_capability" });
                snapshot = snapshot with { RunState = AgentRunState.Failed };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            var dependencyStates = step.DependsOn.Select(id => GetStep(snapshot, id)).ToList();
            if (dependencyStates.Any(dependency => dependency.Status is
                    AgentStepStatus.Failed or AgentStepStatus.VerificationFailed or
                    AgentStepStatus.Denied or AgentStepStatus.OutcomeUnknown or
                    AgentStepStatus.Skipped or AgentStepStatus.Canceled))
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Skipped, ErrorCode = "dependency_failed" });
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                index++;
                continue;
            }

            if (dependencyStates.Any(dependency => dependency.Status is not
                    (AgentStepStatus.Succeeded or AgentStepStatus.Verified)))
            {
                snapshot = snapshot with { RunState = AgentRunState.AwaitingApproval };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            var unresolvedIntent = FindUnresolvedIntent(snapshot, step.StepId);
            if (unresolvedIntent is not null)
            {
                if (descriptor.HasSideEffects)
                {
                    snapshot = SetStep(snapshot, step.StepId,
                        current => current with
                        {
                            Status = AgentStepStatus.OutcomeUnknown,
                            ErrorCode = "interrupted_side_effect"
                        });
                    snapshot = snapshot with { RunState = AgentRunState.OutcomeUnknown };
                    await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                    await AuditAsync(taskId, "agent.step.outcome_unknown",
                        new { stepId = step.StepId, reason = "interrupted_side_effect" }, cancellationToken)
                        .ConfigureAwait(false);
                    return BuildResult(taskId, snapshot, null);
                }

                await AuditAsync(taskId, "agent.step.intent_recovered",
                    new { stepId = step.StepId, attempt = unresolvedIntent.AttemptNumber }, cancellationToken)
                    .ConfigureAwait(false);
            }

            var decision = policy.Evaluate(descriptor, step.Arguments);
            if (decision.Decision == PolicyDecision.Deny)
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Denied, ErrorCode = decision.ReasonCode });
                snapshot = snapshot with { RunState = AgentRunState.Denied };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                await AuditAsync(taskId, "agent.step.denied",
                    new { stepId = step.StepId, reason = decision.ReasonCode }, cancellationToken)
                    .ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            if (decision.Decision == PolicyDecision.RequireApproval)
            {
                var argumentsHash = AgentPlanHashing.HashStep(step.CapabilityId, step.Arguments);
                var approval = await approvalGate.CheckAsync(
                    new ApprovalRequest(taskId, step.StepId, step.CapabilityId, argumentsHash, descriptor.Risk),
                    cancellationToken).ConfigureAwait(false);

                if (approval == ApprovalAvailability.Denied)
                {
                    snapshot = SetStep(snapshot, step.StepId,
                        current => current with { Status = AgentStepStatus.Denied, ErrorCode = "approval_denied" });
                    snapshot = snapshot with { RunState = AgentRunState.Denied };
                    await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                    await AuditAsync(taskId, "agent.step.approval_denied",
                        new { stepId = step.StepId, argumentsHash }, cancellationToken).ConfigureAwait(false);
                    return BuildResult(taskId, snapshot, null);
                }

                if (approval == ApprovalAvailability.NotProvided)
                {
                    snapshot = SetStep(snapshot, step.StepId,
                        current => current with { Status = AgentStepStatus.AwaitingApproval, ErrorCode = "approval_required" });
                    snapshot = snapshot with { RunState = AgentRunState.AwaitingApproval };
                    await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                    await AuditAsync(taskId, "agent.step.awaiting_approval",
                        new { stepId = step.StepId, argumentsHash }, cancellationToken).ConfigureAwait(false);
                    return BuildResult(taskId, snapshot, null);
                }

                await AuditAsync(taskId, "agent.step.approval_granted",
                    new { stepId = step.StepId, argumentsHash }, cancellationToken).ConfigureAwait(false);
            }

            if (state.Attempts >= options.MaxAttemptsPerStep)
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Failed, ErrorCode = "retry_limit" });
                snapshot = snapshot with { RunState = AgentRunState.Failed };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            var attemptNumber = state.Attempts + 1;
            var stepHash = AgentPlanHashing.HashStep(step.CapabilityId, step.Arguments);
            snapshot = snapshot with
            {
                Attempts =
                [
                    .. snapshot.Attempts,
                    new AgentAttemptRecord(step.StepId, step.CapabilityId, attemptNumber, stepHash,
                        AgentAttemptStatus.Intent, null, clock.UtcNow)
                ]
            };
            snapshot = SetStep(snapshot, step.StepId,
                current => current with
                {
                    Status = AgentStepStatus.Running,
                    Attempts = attemptNumber,
                    ErrorCode = null
                });
            await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
            await AuditAsync(taskId, "agent.step.intent",
                new { stepId = step.StepId, capabilityId = step.CapabilityId, attempt = attemptNumber, argumentsHash = stepHash },
                cancellationToken).ConfigureAwait(false);

            if (!adapters.TryGet(step.CapabilityId, out var adapter))
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Failed, ErrorCode = "adapter_unavailable" });
                snapshot = snapshot with { RunState = AgentRunState.Failed };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            // The adapter has not been invoked yet, so cancellation here is unambiguously
            // safe: no side effect can have occurred. The persisted intent is closed with a
            // terminal canceled attempt so it never looks unresolved on inspection.
            if (cancellationToken.IsCancellationRequested)
            {
                snapshot = AppendAttempt(snapshot, step, attemptNumber, stepHash,
                    AgentAttemptStatus.Canceled, "canceled");
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Canceled, ErrorCode = "canceled" });
                snapshot = snapshot with { RunState = AgentRunState.Canceled };
                await PersistAsync(taskId, snapshot, CancellationToken.None).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            CapabilityExecutionResult execution;
            using var stepCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stepCancellation.CancelAfter(TimeSpan.FromSeconds(options.StepTimeoutSeconds));
            try
            {
                execution = await adapter.ExecuteAsync(
                    new CapabilityInvocation(taskId, step.StepId, step.CapabilityId, step.Arguments, attemptNumber),
                    stepCancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return await HandleCancellationAsync(taskId, snapshot, step, descriptor, attemptNumber, stepHash)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                execution = CapabilityExecutionResult.TimedOut(
                    "adapter_timeout", "Capability execution timed out.");
            }
            catch (Exception)
            {
                // Adapter exceptions are never surfaced to the user. A side-effecting adapter
                // may have changed state before throwing, so its outcome is uncertain and it
                // is never retried. A non-side-effecting adapter is retried within the bound.
                execution = descriptor.HasSideEffects
                    ? CapabilityExecutionResult.OutcomeUnknown(
                        "adapter_exception", "A capability adapter failed; the side effect may have occurred.")
                    : CapabilityExecutionResult.Failed(
                        "adapter_exception", "A capability adapter failed.", retryable: true);
            }

            if (execution.Status == CapabilityExecutionStatus.Succeeded)
            {
                snapshot = snapshot with
                {
                    Attempts =
                    [
                        .. snapshot.Attempts,
                        new AgentAttemptRecord(step.StepId, step.CapabilityId, attemptNumber, stepHash,
                            AgentAttemptStatus.Completed, null, clock.UtcNow)
                    ]
                };
                var verified = await VerifyAsync(taskId, snapshot, step, descriptor, attemptNumber, execution, cancellationToken)
                    .ConfigureAwait(false);
                snapshot = verified.Snapshot;
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                await AuditAsync(taskId,
                    verified.VerificationInterrupted ? "agent.step.outcome_unknown" : "agent.step.completed",
                    new
                    {
                        stepId = step.StepId,
                        capabilityId = step.CapabilityId,
                        attempt = attemptNumber,
                        verification = verified.Verification
                    }, cancellationToken).ConfigureAwait(false);

                if (verified.IsSuccess)
                {
                    index++;
                    continue;
                }

                return BuildResult(taskId, snapshot, null);
            }

            var attemptStatus = execution.Status switch
            {
                CapabilityExecutionStatus.Failed => AgentAttemptStatus.Failed,
                CapabilityExecutionStatus.Denied => AgentAttemptStatus.Denied,
                _ => AgentAttemptStatus.OutcomeUnknown
            };
            snapshot = snapshot with
            {
                Attempts =
                [
                    .. snapshot.Attempts,
                    new AgentAttemptRecord(step.StepId, step.CapabilityId, attemptNumber, stepHash,
                        attemptStatus, execution.ErrorCode, clock.UtcNow)
                ]
            };

            if (execution.Status == CapabilityExecutionStatus.Denied)
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Denied, ErrorCode = execution.ErrorCode });
                snapshot = snapshot with { RunState = AgentRunState.Denied };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            if (execution.Status is CapabilityExecutionStatus.Timeout or CapabilityExecutionStatus.OutcomeUnknown)
            {
                // A side-effecting timeout or uncertainty is never retried.
                if (descriptor.HasSideEffects)
                {
                    snapshot = SetStep(snapshot, step.StepId,
                        current => current with
                        {
                            Status = AgentStepStatus.OutcomeUnknown,
                            ErrorCode = execution.ErrorCode ?? "outcome_unknown"
                        });
                    snapshot = snapshot with { RunState = AgentRunState.OutcomeUnknown };
                    await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                    return BuildResult(taskId, snapshot, null);
                }

                if (attemptNumber < options.MaxAttemptsPerStep)
                {
                    snapshot = SetStep(snapshot, step.StepId,
                        current => current with { Status = AgentStepStatus.Pending, ErrorCode = null });
                    await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                // A non-side-effecting timeout is bounded and ends as a normal failure.
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with
                    {
                        Status = AgentStepStatus.Failed,
                        ErrorCode = execution.ErrorCode ?? "step_failed"
                    });
                snapshot = snapshot with { RunState = AgentRunState.Failed };
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                return BuildResult(taskId, snapshot, null);
            }

            if (execution.Retryable &&
                !descriptor.HasSideEffects &&
                attemptNumber < options.MaxAttemptsPerStep)
            {
                snapshot = SetStep(snapshot, step.StepId,
                    current => current with { Status = AgentStepStatus.Pending, ErrorCode = null });
                await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
                await AuditAsync(taskId, "agent.step.retry",
                    new { stepId = step.StepId, attempt = attemptNumber, errorCode = execution.ErrorCode },
                    cancellationToken).ConfigureAwait(false);
                continue;
            }

            snapshot = SetStep(snapshot, step.StepId,
                current => current with
                {
                    Status = AgentStepStatus.Failed,
                    ErrorCode = execution.ErrorCode ?? "step_failed"
                });
            snapshot = snapshot with { RunState = AgentRunState.Failed };
            await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
            return BuildResult(taskId, snapshot, null);
        }

        snapshot = snapshot with { RunState = Classify(snapshot.Steps) };
        await PersistAsync(taskId, snapshot, cancellationToken).ConfigureAwait(false);
        return BuildResult(taskId, snapshot, null);
    }

    private async Task<(AgentRunSnapshot Snapshot, bool IsSuccess, string Verification, bool VerificationInterrupted)> VerifyAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        AgentPlanStep step,
        CapabilityDescriptor descriptor,
        int attemptNumber,
        CapabilityExecutionResult execution,
        CancellationToken cancellationToken)
    {
        if (!descriptor.RequiresVerification)
        {
            snapshot = SetStep(snapshot, step.StepId,
                current => current with { Status = AgentStepStatus.Succeeded });
            return (snapshot, true, "not_required", false);
        }

        if (!verifiers.TryGet(step.CapabilityId, out var verifier))
        {
            snapshot = SetStep(snapshot, step.StepId,
                current => current with
                {
                    Status = AgentStepStatus.Failed,
                    ErrorCode = "verification_unavailable"
                });
            snapshot = snapshot with { RunState = AgentRunState.Failed };
            return (snapshot, false, "unavailable", false);
        }

        VerificationResult verification;
        try
        {
            verification = await verifier.VerifyAsync(
                new CapabilityInvocation(taskId, step.StepId, step.CapabilityId, step.Arguments, attemptNumber),
                execution,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The adapter reported success but verification did not finish. The action may
            // have occurred, so the outcome is uncertain rather than canceled.
            snapshot = SetStep(snapshot, step.StepId,
                current => current with
                {
                    Status = AgentStepStatus.OutcomeUnknown,
                    ErrorCode = "verification_interrupted"
                });
            snapshot = snapshot with { RunState = AgentRunState.OutcomeUnknown };
            return (snapshot, false, "interrupted", true);
        }
        catch (Exception)
        {
            verification = VerificationResult.Unavailable("Verifier failed.");
        }

        if (verification.Status == VerificationStatus.Verified)
        {
            snapshot = SetStep(snapshot, step.StepId,
                current => current with { Status = AgentStepStatus.Verified, Verification = "verified" });
            return (snapshot, true, "verified", false);
        }

        snapshot = snapshot with
        {
            Attempts =
            [
                .. snapshot.Attempts,
                new AgentAttemptRecord(step.StepId, step.CapabilityId, attemptNumber,
                    AgentPlanHashing.HashStep(step.CapabilityId, step.Arguments),
                    AgentAttemptStatus.VerificationFailed, verification.ErrorCode, clock.UtcNow)
            ]
        };
        snapshot = SetStep(snapshot, step.StepId,
            current => current with
            {
                Status = AgentStepStatus.VerificationFailed,
                ErrorCode = verification.ErrorCode ?? "verification_failed",
                Verification = verification.Status.ToString()
            });
        snapshot = snapshot with { RunState = AgentRunState.Failed };
        return (snapshot, false, verification.Status.ToString(), false);
    }

    private async Task<AgentExecutionResult> HandleCancellationAsync(
        string taskId,
        AgentRunSnapshot snapshot,
        AgentPlanStep step,
        CapabilityDescriptor descriptor,
        int attemptNumber,
        string stepHash)
    {
        if (descriptor.HasSideEffects)
        {
            // The adapter was already invoked and may have changed state before honoring
            // cancellation. Cancellation must not claim that nothing happened, and the
            // uncertain side effect must never be replayed.
            snapshot = AppendAttempt(snapshot, step, attemptNumber, stepHash,
                AgentAttemptStatus.OutcomeUnknown, "canceled_side_effect");
            snapshot = SetStep(snapshot, step.StepId,
                current => current with
                {
                    Status = AgentStepStatus.OutcomeUnknown,
                    ErrorCode = "canceled_side_effect"
                });
            snapshot = snapshot with { RunState = AgentRunState.OutcomeUnknown };
            await PersistAsync(taskId, snapshot, CancellationToken.None).ConfigureAwait(false);
            await AuditAsync(taskId, "agent.step.outcome_unknown",
                new { stepId = step.StepId, reason = "canceled_side_effect" }, CancellationToken.None)
                .ConfigureAwait(false);
            return BuildResult(taskId, snapshot, null);
        }

        // A non-side-effecting adapter cannot have changed durable state, so cancellation is
        // safe to report as canceled. Close the persisted intent with a terminal canceled
        // attempt so no unresolved intent remains in durable state.
        snapshot = AppendAttempt(snapshot, step, attemptNumber, stepHash,
            AgentAttemptStatus.Canceled, "canceled");
        snapshot = SetStep(snapshot, step.StepId,
            current => current with { Status = AgentStepStatus.Canceled, ErrorCode = "canceled" });
        snapshot = snapshot with { RunState = AgentRunState.Canceled };
        await PersistAsync(taskId, snapshot, CancellationToken.None).ConfigureAwait(false);
        return BuildResult(taskId, snapshot, null);
    }

    private AgentRunSnapshot AppendAttempt(
        AgentRunSnapshot snapshot,
        AgentPlanStep step,
        int attemptNumber,
        string stepHash,
        AgentAttemptStatus status,
        string? errorCode) =>
        snapshot with
        {
            Attempts =
            [
                .. snapshot.Attempts,
                new AgentAttemptRecord(step.StepId, step.CapabilityId, attemptNumber, stepHash,
                    status, errorCode, clock.UtcNow)
            ]
        };

    private static AgentAttemptRecord? FindUnresolvedIntent(AgentRunSnapshot snapshot, string stepId)
    {
        var attempts = snapshot.Attempts.Where(attempt => attempt.StepId == stepId).ToList();
        if (attempts.Count == 0)
        {
            return null;
        }

        var latest = attempts.Max(attempt => attempt.AttemptNumber);
        var latestAttempts = attempts.Where(attempt => attempt.AttemptNumber == latest).ToList();
        return latestAttempts.All(attempt => attempt.Status == AgentAttemptStatus.Intent)
            ? latestAttempts[0]
            : null;
    }

    private static AgentStepState GetStep(AgentRunSnapshot snapshot, string stepId) =>
        snapshot.Steps.FirstOrDefault(step => step.StepId == stepId)
        ?? throw new InvalidOperationException($"Step '{stepId}' is missing from the persisted snapshot.");

    private static AgentRunSnapshot SetStep(
        AgentRunSnapshot snapshot,
        string stepId,
        Func<AgentStepState, AgentStepState> update) =>
        snapshot with
        {
            Steps = snapshot.Steps
                .Select(step => step.StepId == stepId ? update(step) : step)
                .ToList()
        };

    private Task PersistAsync(string taskId, AgentRunSnapshot snapshot, CancellationToken cancellationToken) =>
        store.SaveSnapshotAsync(taskId, snapshot, clock.UtcNow, DurableToken(cancellationToken));

    private Task AuditAsync(string taskId, string eventType, object details, CancellationToken cancellationToken) =>
        store.AppendAuditAsync(taskId, eventType,
            JsonSerializer.Serialize(details), clock.UtcNow, DurableToken(cancellationToken));

    // Cancellation must never prevent a terminal or uncertain state from being written. When a
    // caller token is already canceled, finish the durable write instead of aborting it.
    private static CancellationToken DurableToken(CancellationToken cancellationToken) =>
        cancellationToken.IsCancellationRequested ? CancellationToken.None : cancellationToken;

    private static AgentRunState Classify(List<AgentStepState> steps)
    {
        if (steps.Any(step => step.Status == AgentStepStatus.AwaitingApproval))
        {
            return AgentRunState.AwaitingApproval;
        }

        if (steps.Any(step => step.Status == AgentStepStatus.Denied))
        {
            return AgentRunState.Denied;
        }

        if (steps.Any(step => step.Status == AgentStepStatus.OutcomeUnknown))
        {
            return AgentRunState.OutcomeUnknown;
        }

        if (steps.Any(step => step.Status is AgentStepStatus.Failed or AgentStepStatus.VerificationFailed))
        {
            return steps.Any(step => step.Status is AgentStepStatus.Succeeded or AgentStepStatus.Verified)
                ? AgentRunState.Partial
                : AgentRunState.Failed;
        }

        if (steps.Any(step => step.Status is AgentStepStatus.Pending or AgentStepStatus.Running))
        {
            return AgentRunState.Blocked;
        }

        if (steps.Any(step => step.Status is AgentStepStatus.Skipped))
        {
            return steps.Any(step => step.Status is AgentStepStatus.Succeeded or AgentStepStatus.Verified)
                ? AgentRunState.Partial
                : AgentRunState.Blocked;
        }

        return steps.All(step => step.Status is AgentStepStatus.Succeeded or AgentStepStatus.Verified)
            ? AgentRunState.Succeeded
            : AgentRunState.Blocked;
    }

    private static AgentExecutionResult InvalidPlanResult(
        string taskId,
        AgentPlan plan,
        AgentPlanValidationResult validation)
    {
        var report = new AgentExecutionReport(
            1,
            AgentExecutionReport.ReportKind,
            taskId,
            AgentRunState.Failed.ToString(),
            string.Empty,
            plan.Summary,
            [],
            [],
            [],
            [],
            []);
        return new AgentExecutionResult(report,
            new IpcError(validation.ErrorCode ?? "invalid_plan",
                validation.ErrorMessage ?? "Action plan was invalid."));
    }

    private static AgentExecutionResult PlanMismatchResult(string taskId, AgentRunSnapshot snapshot)
    {
        var report = new AgentExecutionReport(
            1,
            AgentExecutionReport.ReportKind,
            taskId,
            AgentRunState.Failed.ToString(),
            snapshot.PlanHash,
            snapshot.Plan.Summary,
            snapshot.Plan.Steps.Select(step => new AgentStepReport(
                step.StepId, step.CapabilityId, step.Description,
                GetStep(snapshot, step.StepId).Status.ToString(),
                GetStep(snapshot, step.StepId).Attempts,
                GetStep(snapshot, step.StepId).ErrorCode,
                GetStep(snapshot, step.StepId).Verification)).ToList(),
            [],
            [],
            [],
            []);
        return new AgentExecutionResult(report,
            new IpcError("plan_mismatch", "A different plan was already persisted for this task."));
    }

    private static AgentExecutionResult BuildResult(
        string taskId,
        AgentRunSnapshot snapshot,
        IpcError? error)
    {
        var steps = snapshot.Plan.Steps.Select(step =>
        {
            var state = GetStep(snapshot, step.StepId);
            return new AgentStepReport(
                step.StepId,
                step.CapabilityId,
                step.Description,
                state.Status.ToString(),
                state.Attempts,
                state.ErrorCode,
                state.Verification);
        }).ToList();

        var completed = snapshot.Steps
            .Where(step => step.Status is AgentStepStatus.Succeeded or AgentStepStatus.Verified)
            .Select(step => step.StepId)
            .ToList();
        var failed = snapshot.Steps
            .Where(step => step.Status is AgentStepStatus.Failed or AgentStepStatus.VerificationFailed or
                AgentStepStatus.Denied or AgentStepStatus.OutcomeUnknown)
            .Select(step => step.StepId)
            .ToList();
        var pending = snapshot.Steps
            .Where(step => step.Status is AgentStepStatus.Pending or AgentStepStatus.Running or
                AgentStepStatus.Skipped or AgentStepStatus.Canceled)
            .Select(step => step.StepId)
            .ToList();
        var awaitingApproval = snapshot.Steps
            .Where(step => step.Status == AgentStepStatus.AwaitingApproval)
            .Select(step => step.StepId)
            .ToList();

        var report = new AgentExecutionReport(
            1,
            AgentExecutionReport.ReportKind,
            taskId,
            snapshot.RunState.ToString(),
            snapshot.PlanHash,
            snapshot.Plan.Summary,
            steps,
            completed,
            failed,
            pending,
            awaitingApproval);

        return new AgentExecutionResult(report, error ?? ErrorFor(snapshot.RunState));
    }

    private static IpcError? ErrorFor(AgentRunState state) => state switch
    {
        AgentRunState.Succeeded => null,
        AgentRunState.Denied => new IpcError("action_denied", "One or more actions were denied by policy."),
        AgentRunState.AwaitingApproval => new IpcError("approval_required", "One or more actions require approval."),
        AgentRunState.OutcomeUnknown => new IpcError("outcome_unknown", "A side effect has an uncertain outcome."),
        AgentRunState.Partial => new IpcError("partial_completion", "Only part of the plan completed."),
        AgentRunState.Failed => new IpcError("step_failed", "A plan step failed."),
        AgentRunState.Blocked => new IpcError("workflow_blocked", "The workflow could not complete."),
        AgentRunState.Canceled => null,
        _ => new IpcError("workflow_incomplete", "The workflow did not reach a terminal state.")
    };
}
