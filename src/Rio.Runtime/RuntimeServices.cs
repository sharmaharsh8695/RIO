using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Rio.Contracts;
using Rio.Core;
using Rio.Experience;
using Rio.Memory;
using Rio.Persistence;

namespace Rio.Runtime;

public sealed class RuntimeInitializationService(
    SqliteDatabase database,
    ITaskRepository repository,
    ILogger<RuntimeInitializationService> logger,
    ExperienceRuntimeCoordinator? experience = null) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var result = await database.InitializeAsync(cancellationToken).ConfigureAwait(false);
        if (result.WasMigrated)
        {
            var rowCounts = result.TableCounts is null
                ? "not_recorded"
                : string.Join(
                    ",",
                    result.TableCounts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                        .Select(pair => $"{pair.Key}={pair.Value}"));
            logger.LogInformation(
                "Database schema migrated from version {FromVersion} to {ToVersion} in {DurationMs} ms; row counts {RowCounts}; verified backup retained: {BackupRetained}.",
                result.FromVersion, result.ToVersion, (long)result.Duration.TotalMilliseconds,
                rowCounts, result.BackupPath is not null);
        }

        if (experience is not null)
        {
            await experience.InitializeAsync(cancellationToken).ConfigureAwait(false);
        }

        await repository.RecoverAfterUncleanShutdownAsync(cancellationToken).ConfigureAwait(false);
        if (experience is not null)
        {
            await experience.ReconcileAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("Runtime storage initialized; prior incomplete tasks were classified without automatic resume.");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class SingleInstanceService(ILogger<SingleInstanceService> logger) : IHostedService, IDisposable
{
    private FileStream? _lockFile;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            throw new InvalidOperationException("Per-user application data directory is unavailable.");
        }

        var directory = Path.Combine(localAppData, "RIO");
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, "runtime.lock");
        try
        {
            _lockFile = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception)
        {
            throw new InvalidOperationException("Another RIO runtime instance is already running.", exception);
        }

        logger.LogInformation("RIO runtime single-instance lock acquired.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose()
    {
        _lockFile?.Dispose();
        _lockFile = null;
    }
}

public sealed class RuntimeRequestHandler(
    ITaskRepository repository,
    IModelProvider provider,
    ILogger<RuntimeRequestHandler> logger,
    IMemoryStore? memoryStore = null,
    MemoryOptions? memoryOptions = null,
    ExperienceRuntimeCoordinator? experience = null,
    IExperienceStore? experienceStore = null,
    ExperienceRuntimeOptions? experienceOptions = null) : IRioRequestHandler
{
    private bool MemoryEnabled => memoryStore is not null && memoryOptions?.Enabled == true;

    private IExperienceStore? ResolvedExperienceStore =>
        experienceStore ?? experience?.Store;

    private ExperienceRuntimeOptions? ResolvedExperienceOptions =>
        experienceOptions ?? experience?.Options;

    private bool ExperienceEnabled =>
        ResolvedExperienceOptions is { Enabled: true } && ResolvedExperienceStore is not null;

    public async Task<IpcResponseEnvelope> HandleAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        try
        {
            return request.Operation switch
            {
                Protocol.Health => IsEmptyObject(request.Payload)
                    ? await HealthAsync(request, cancellationToken).ConfigureAwait(false)
                    : Error(request, "invalid_request", "Health payload must be an empty object."),
                Protocol.SubmitText => await SubmitAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.GetTask => await GetTaskAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.CancelTask => await CancelAsync(request, cancellationToken).ConfigureAwait(false),
                _ when Protocol.IsMemoryOperation(request.Operation) =>
                    await MemoryOperationAsync(request, cancellationToken).ConfigureAwait(false),
                _ when Protocol.IsExperienceOperation(request.Operation) =>
                    await ExperienceOperationAsync(request, cancellationToken).ConfigureAwait(false),
                _ => Error(request, "invalid_request", "Operation is not supported.")
            };
        }
        catch (IdempotencyConflictException)
        {
            return Error(request, "request_not_idempotent", "Submission ID was used with different text.");
        }
        catch (TaskNotCancellableException)
        {
            return Error(request, "task_not_cancellable", "Task is not cancellable in its current state.");
        }
        catch (RuntimeQueueFullException)
        {
            return new IpcResponseEnvelope(request.ProtocolVersion, request.RequestId, "error", null,
                new IpcError("runtime_unavailable", "Runtime task queue is full; retry later.", true));
        }
        catch (ArgumentException exception)
        {
            return Error(request, "invalid_request", exception.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Error(request, "deadline_exceeded", "Request deadline expired.");
        }
        catch (Exception exception)
        {
            logger.LogError("Request {RequestId} failed: {ErrorType}", request.RequestId, exception.GetType().Name);
            return Error(request, "storage_error", "Request could not be completed.");
        }
    }

    private async Task<IpcResponseEnvelope> HealthAsync(IpcRequestEnvelope request, CancellationToken token)
    {
        var providerHealth = await provider.GetHealthAsync(token).ConfigureAwait(false);
        var providerText = providerHealth.State switch
        {
            ModelProviderHealth.Reachable => "reachable",
            ModelProviderHealth.Unavailable => "unavailable",
            _ => "not_checked"
        };
        var runtimeState = providerHealth.State == ModelProviderHealth.Unavailable ? "degraded" : "ready";
        var result = new HealthResult(
            runtimeState, "1.0.0", "ready", providerText, request.ProtocolVersion,
            Protocol.GetSupportedOperations(request.ProtocolVersion, MemoryEnabled, ExperienceEnabled));
        return Success(request, result);
    }

    private async Task<IpcResponseEnvelope> SubmitAsync(IpcRequestEnvelope request, CancellationToken token)
    {
        if (!TryPayload<SubmitTextRequest>(request.Payload, ["clientSubmissionId", "text"], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ClientSubmissionId) ||
            payload.ClientSubmissionId.Length > 128)
        {
            return Error(request, "invalid_request", "Submit payload is invalid.");
        }

        ReasoningLimits.ValidateInput(payload.Text);
        if (CredentialInputDetector.ContainsCredentialLikeContent(payload.Text))
        {
            return Error(request, "credential_like_input",
                "Submission was rejected because it appears to contain credential-like content. Remove credentials and try again.");
        }

        var created = await repository.CreateSubmissionAsync(
            payload.ClientSubmissionId, payload.Text, token).ConfigureAwait(false);
        if (created.WasCreated && experience is not null)
        {
            await experience.MarkPendingAsync(created.Task.TaskId, token).ConfigureAwait(false);
        }

        return Success(request, new SubmitTextResult(created.Task.TaskId, StateName(created.Task.State)));
    }

    private async Task<IpcResponseEnvelope> GetTaskAsync(IpcRequestEnvelope request, CancellationToken token)
    {
        if (!TryPayload<GetTaskRequest>(request.Payload, ["taskId"], out var payload) ||
            payload is null || !Guid.TryParseExact(payload.TaskId, "N", out _))
        {
            return Error(request, "invalid_request", "Get-task payload is invalid.");
        }

        var task = await repository.GetTaskAsync(payload.TaskId, token).ConfigureAwait(false);
        if (task is null)
        {
            return Error(request, "task_not_found", "Task was not found.");
        }

        return Success(request, new TaskView(task.TaskId, StateName(task.State),
            task.CreatedUtc, task.UpdatedUtc, task.Result, task.Error));
    }

    private async Task<IpcResponseEnvelope> CancelAsync(IpcRequestEnvelope request, CancellationToken token)
    {
        if (!TryPayload<CancelTaskRequest>(request.Payload, ["taskId"], out var payload) ||
            payload is null || !Guid.TryParseExact(payload.TaskId, "N", out _))
        {
            return Error(request, "invalid_request", "Cancel-task payload is invalid.");
        }

        var prior = await repository.GetTaskAsync(payload.TaskId, token).ConfigureAwait(false);
        if (prior is null)
        {
            return Error(request, "task_not_found", "Task was not found.");
        }

        var canRequestCancellation = prior.State is TaskState.Queued or TaskState.Running or TaskState.CancelRequested;
        if (canRequestCancellation && experience is not null)
        {
            await experience.MarkPendingAsync(prior.TaskId, token).ConfigureAwait(false);
        }

        var updated = await repository.RequestCancellationAsync(payload.TaskId, token).ConfigureAwait(false);
        if (updated is null)
        {
            return Error(request, "task_not_found", "Task was not found.");
        }

        if (canRequestCancellation && experience is not null && updated.State == TaskState.Canceled)
        {
            await experience.RecordTerminalTaskAsync(updated, CancellationToken.None).ConfigureAwait(false);
        }

        var cancellation = TaskStateMachine.IsTerminal(prior.State)
            ? "already_terminal"
            : prior.CancellationRequested || prior.State == TaskState.CancelRequested
                ? "already_requested"
                : "requested";
        return Success(request, new CancelTaskResult(updated.TaskId, cancellation));
    }

    private async Task<IpcResponseEnvelope> ExperienceOperationAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (request.ProtocolVersion < 2)
        {
            return Error(request, Protocol.UnknownOperation,
                "Operation is not available for this protocol version.");
        }

        if (!ExperienceEnabled)
        {
            return Error(request, Protocol.FeatureDisabled, "Experience is disabled.");
        }

        try
        {
            return request.Operation switch
            {
                Protocol.ExperienceList =>
                    await ExperienceListAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.ExperienceGet =>
                    await ExperienceGetAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.ExperienceDelete =>
                    await ExperienceDeleteAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.FollowUpList =>
                    await FollowUpListAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.FollowUpUpdate =>
                    await FollowUpUpdateAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.ExperienceCorrect =>
                    await ExperienceCorrectAsync(request, cancellationToken).ConfigureAwait(false),
                _ => Error(request, "invalid_request", "Operation is not supported.")
            };
        }
        catch (ExperienceCredentialLikeException)
        {
            return Error(request, Protocol.CredentialLikeInput,
                "Input was rejected because it appears to contain credential-like content.");
        }
        catch (ExperienceValidationException)
        {
            return Error(request, "invalid_request", "Experience request is invalid.");
        }
        catch (ExperienceNotFoundException)
        {
            return Error(request, Protocol.NotFound, "Resource was not found.");
        }
        catch (ExperienceConflictException)
        {
            return Error(request, Protocol.Conflict,
                "The requested change conflicts with current experience state.");
        }
        catch (ExperienceOperationIdConflictException)
        {
            return Error(request, Protocol.OperationIdConflict,
                "operationId was already used for a different request.");
        }
        catch (ExperienceResultTooLargeException)
        {
            return Error(request, Protocol.ResultTooLarge, "Response exceeds the allowed size.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                "Experience request {RequestId} failed: {ErrorType}",
                request.RequestId, exception.GetType().Name);
            return Error(request, "storage_error", "Request could not be completed.");
        }
    }

    private IpcResponseEnvelope? CheckConfiguredExperienceScope(
        IpcRequestEnvelope request,
        string? scopeId)
    {
        if (scopeId is null)
        {
            return Error(request, "invalid_request", "Experience request is invalid.");
        }

        try
        {
            ExperiencePolicy.ValidateScopeId(scopeId);
        }
        catch (ExperienceValidationException)
        {
            return Error(request, "invalid_request", "Experience request is invalid.");
        }

        if (!string.Equals(scopeId, ResolvedExperienceOptions!.ScopeId, StringComparison.Ordinal))
        {
            return Error(request, Protocol.ScopeDenied, "Requested scope is not available.");
        }

        return null;
    }

    private async Task<IpcResponseEnvelope> ExperienceListAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<ExperienceListRequest>(request.Payload, ["scopeId"],
                ["outcome", "entityId", "createdFromUtc", "createdToUtc", "limit",
                 "continuationToken"], out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Experience-list payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        ExperienceOutcome? outcome = null;
        if (payload.Outcome is not null)
        {
            if (!ExperiencePolicy.TryParseWire<ExperienceOutcome>(payload.Outcome, out var parsed))
            {
                return Error(request, "invalid_request", "Experience-list payload is invalid.");
            }

            outcome = parsed;
        }

        var query = new ExperienceQuery
        {
            ScopeId = payload.ScopeId,
            Outcome = outcome,
            EntityId = payload.EntityId,
            CreatedFromUtc = payload.CreatedFromUtc,
            CreatedToUtc = payload.CreatedToUtc,
            Limit = payload.Limit ?? ExperiencePolicy.DefaultListLimit,
            ContinuationToken = payload.ContinuationToken
        };
        var store = ResolvedExperienceStore!;
        var page = await store.SearchBoundedAsync(query, (candidates, tokenFor) =>
            SelectFittingCount(candidates, count =>
                BuildExperienceListEnvelope(request, candidates, count, tokenFor)),
            cancellationToken).ConfigureAwait(false);
        var result = new ExperienceListResult(
            page.Items.Select(ToExperienceSummary).ToArray(),
            page.ContinuationToken);
        return EnsureExperienceFits(request, Success(request, result));
    }

    private async Task<IpcResponseEnvelope> ExperienceGetAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<ExperienceGetRequest>(request.Payload,
                ["scopeId", "experienceId", "section"], ["limit", "continuationToken"],
                out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Experience-get payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        var section = payload.Section;
        var isChildSection = section is "decisions" or "followups" or "entities" or "artifacts";
        var isScalarSection = section is "overview" or "objective" or "summaries";
        if (!isChildSection && !isScalarSection)
        {
            return Error(request, "invalid_request", "Experience-get payload is invalid.");
        }

        if (!isChildSection &&
            (request.Payload.TryGetProperty("limit", out _) ||
             request.Payload.TryGetProperty("continuationToken", out _)))
        {
            return Error(request, "invalid_request", "Experience-get payload is invalid.");
        }

        var limit = payload.Limit ?? ExperiencePolicy.DefaultListLimit;
        ExperiencePolicy.ValidateExperienceId(payload.ExperienceId);
        if (isChildSection)
        {
            ExperiencePolicy.ValidateExperienceGet(
                payload.ScopeId, payload.ExperienceId, limit, payload.ContinuationToken);
        }

        var store = ResolvedExperienceStore!;
        if (isScalarSection)
        {
            var record = await store.GetBaseAsync(
                payload.ExperienceId, payload.ScopeId, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                return Error(request, Protocol.NotFound, "Resource was not found.");
            }

            IpcResponseEnvelope response = section switch
            {
                "overview" => Success(request, new ExperienceOverviewResult(
                    record.ExperienceId,
                    record.TaskId,
                    record.SessionId,
                    record.ScopeId,
                    ExperiencePolicy.ToWire(record.Outcome),
                    ExperiencePolicy.ToWire(record.Status),
                    ExperiencePolicy.Format(record.CreatedUtc),
                    record.StartedUtc is { } started ? ExperiencePolicy.Format(started) : null,
                    record.CompletedUtc is { } completed ? ExperiencePolicy.Format(completed) : null,
                    record.LastVerifiedUtc is { } verified ? ExperiencePolicy.Format(verified) : null,
                    record.ContentHash,
                    record.DerivedStale)),
                "objective" => Success(request, new ExperienceObjectiveResult(
                    record.ExperienceId,
                    record.ScopeId,
                    record.TaskId,
                    record.Objective,
                    record.ObjectiveHash,
                    record.ContentHash)),
                _ => Success(request, new ExperienceSummariesResult(
                    record.ExperienceId,
                    record.ScopeId,
                    record.ExecutionSummary,
                    record.OutcomeSummary,
                    record.DecisionSummary,
                    record.ContentHash))
            };
            return EnsureExperienceFits(request, response);
        }

        switch (section)
        {
            case "decisions":
            {
                var page = await store.GetDecisionPageAsync(
                    payload.ExperienceId, payload.ScopeId, limit, payload.ContinuationToken,
                    (candidates, tokenFor) => SelectFittingCount(candidates, count =>
                        BuildExperienceDecisionsEnvelope(
                            request, payload.ExperienceId, candidates, count, tokenFor)),
                    cancellationToken).ConfigureAwait(false);
                var result = new ExperienceDecisionsResult(
                    payload.ExperienceId,
                    page.Items.Select(ToDecisionView).ToArray(),
                    page.ContinuationToken);
                return EnsureExperienceFits(request, Success(request, result));
            }
            case "followups":
            {
                var page = await store.GetFollowUpPageAsync(
                    payload.ExperienceId, payload.ScopeId, limit, payload.ContinuationToken,
                    (candidates, tokenFor) => SelectFittingCount(candidates, count =>
                        BuildExperienceFollowUpsEnvelope(
                            request, payload.ExperienceId, candidates, count, tokenFor)),
                    cancellationToken).ConfigureAwait(false);
                var result = new ExperienceFollowUpsResult(
                    payload.ExperienceId,
                    page.Items.Select(ToFollowUpView).ToArray(),
                    page.ContinuationToken);
                return EnsureExperienceFits(request, Success(request, result));
            }
            case "entities":
            {
                var page = await store.GetEntityLinkPageAsync(
                    payload.ExperienceId, payload.ScopeId, limit, payload.ContinuationToken,
                    (candidates, tokenFor) => SelectFittingCount(candidates, count =>
                        BuildExperienceEntitiesEnvelope(
                            request, payload.ExperienceId, candidates, count, tokenFor)),
                    cancellationToken).ConfigureAwait(false);
                var result = new ExperienceEntitiesResult(
                    payload.ExperienceId,
                    page.Items.Select(ToEntityLinkView).ToArray(),
                    page.ContinuationToken);
                return EnsureExperienceFits(request, Success(request, result));
            }
            default:
            {
                var page = await store.GetArtifactLinkPageAsync(
                    payload.ExperienceId, payload.ScopeId, limit, payload.ContinuationToken,
                    (candidates, tokenFor) => SelectFittingCount(candidates, count =>
                        BuildExperienceArtifactsEnvelope(
                            request, payload.ExperienceId, candidates, count, tokenFor)),
                    cancellationToken).ConfigureAwait(false);
                var result = new ExperienceArtifactsResult(
                    payload.ExperienceId,
                    page.Items.Select(ToArtifactLinkView).ToArray(),
                    page.ContinuationToken);
                return EnsureExperienceFits(request, Success(request, result));
            }
        }
    }

    private async Task<IpcResponseEnvelope> ExperienceDeleteAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<ExperienceDeleteRequest>(request.Payload,
                ["scopeId", "experienceId", "operationId", "reasonCode"], [], out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Experience-delete payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        ExperiencePolicy.ValidateExperienceId(payload.ExperienceId);
        ExperiencePolicy.ValidateOperationId(payload.OperationId);
        ExperiencePolicy.ValidateReasonCode(payload.ReasonCode);
        var result = await ResolvedExperienceStore!.DeleteAsync(
            payload.ExperienceId, payload.ScopeId, payload.OperationId, payload.ReasonCode,
            cancellationToken).ConfigureAwait(false);
        var response = new ExperienceDeleteIpcResult(
            result.ExperienceId,
            result.ScopeId,
            result.TaskId,
            ExperiencePolicy.ToWire(result.Outcome),
            result.TombstoneId,
            result.AlreadyDeleted);
        return EnsureExperienceFits(request, Success(request, response));
    }

    private async Task<IpcResponseEnvelope> FollowUpListAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<FollowUpListRequest>(request.Payload, ["scopeId"],
                ["experienceId", "state", "sourceKind", "limit", "continuationToken"],
                out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Followup-list payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        FollowUpState? state = null;
        if (payload.State is not null)
        {
            if (!ExperiencePolicy.TryParseWire<FollowUpState>(payload.State, out var parsedState))
            {
                return Error(request, "invalid_request", "Followup-list payload is invalid.");
            }

            state = parsedState;
        }

        FollowUpSourceKind? sourceKind = null;
        if (payload.SourceKind is not null)
        {
            if (!ExperiencePolicy.TryParseWire<FollowUpSourceKind>(
                    payload.SourceKind, out var parsedSourceKind))
            {
                return Error(request, "invalid_request", "Followup-list payload is invalid.");
            }

            sourceKind = parsedSourceKind;
        }

        var query = new FollowUpQuery
        {
            ScopeId = payload.ScopeId,
            ExperienceId = payload.ExperienceId,
            State = state,
            SourceKind = sourceKind,
            Limit = payload.Limit ?? ExperiencePolicy.DefaultListLimit,
            ContinuationToken = payload.ContinuationToken
        };
        var store = ResolvedExperienceStore!;
        var page = await store.ListFollowUpsAsync(query, (candidates, tokenFor) =>
            SelectFittingCount(candidates, count =>
                BuildFollowUpListEnvelope(request, candidates, count, tokenFor)),
            cancellationToken).ConfigureAwait(false);
        var result = new FollowUpListResult(
            page.Items.Select(ToFollowUpView).ToArray(),
            page.ContinuationToken);
        return EnsureExperienceFits(request, Success(request, result));
    }

    private async Task<IpcResponseEnvelope> FollowUpUpdateAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<FollowUpUpdateRequest>(request.Payload,
                ["scopeId", "followUpId", "operationId", "expectedVersion", "reasonCode",
                 "text", "dueUtc", "priority", "state"], [], out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Followup-update payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        if (!ExperiencePolicy.TryParseWire<FollowUpState>(payload.State, out var state))
        {
            return Error(request, "invalid_request", "Followup-update payload is invalid.");
        }

        ExperiencePolicy.ValidateFollowUpUpdate(
            payload.ScopeId,
            payload.FollowUpId,
            payload.OperationId,
            payload.ExpectedVersion,
            payload.ReasonCode,
            payload.Text,
            payload.Priority,
            state);
        var updated = await ResolvedExperienceStore!.UpdateFollowUpAsync(
            payload.ScopeId,
            payload.FollowUpId,
            payload.OperationId,
            payload.ExpectedVersion,
            payload.ReasonCode,
            payload.Text,
            payload.DueUtc,
            payload.Priority,
            state,
            cancellationToken).ConfigureAwait(false);
        return EnsureExperienceFits(request, Success(request, ToFollowUpView(updated)));
    }

    private async Task<IpcResponseEnvelope> ExperienceCorrectAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<ExperienceCorrectRequest>(request.Payload,
                ["scopeId", "experienceId", "operationId", "expectedContentHash", "reasonCode",
                 "executionSummary", "outcomeSummary", "decisionSummary"], [], out var payload) ||
            payload is null)
        {
            return Error(request, "invalid_request", "Experience-correct payload is invalid.");
        }

        var scopeError = CheckConfiguredExperienceScope(request, payload.ScopeId);
        if (scopeError is not null)
        {
            return scopeError;
        }

        ExperiencePolicy.ValidateCorrection(
            payload.ScopeId,
            payload.ExperienceId,
            payload.OperationId,
            payload.ExpectedContentHash,
            payload.ReasonCode,
            payload.ExecutionSummary,
            payload.OutcomeSummary,
            payload.DecisionSummary);
        var result = await ResolvedExperienceStore!.CorrectAsync(
            payload.ExperienceId,
            payload.ScopeId,
            payload.OperationId,
            payload.ExpectedContentHash,
            payload.ReasonCode,
            payload.ExecutionSummary,
            payload.OutcomeSummary,
            payload.DecisionSummary,
            cancellationToken).ConfigureAwait(false);
        return EnsureExperienceFits(request, Success(request, new ExperienceCorrectResult(
            result.ExperienceId,
            result.TaskId,
            result.ScopeId,
            result.ContentHash,
            result.ChangedFields.ToArray())));
    }

    private static int SelectFittingCount<T>(
        IReadOnlyList<T> candidates,
        Func<int, IpcResponseEnvelope> envelopeForCount)
    {
        if (candidates.Count == 0)
        {
            return 0;
        }

        if (candidates.Count == 1)
        {
            if (!FitsResultBudget(envelopeForCount(1)))
            {
                throw new ExperienceResultTooLargeException("Response exceeds the allowed size.");
            }

            return 1;
        }

        // The last item drops the continuation token, which can make the full page smaller than
        // the page just below it. Check the full page first so size monotonicity is only assumed
        // for counts where a continuation token is always present.
        if (FitsResultBudget(envelopeForCount(candidates.Count)))
        {
            return candidates.Count;
        }

        if (!FitsResultBudget(envelopeForCount(1)))
        {
            throw new ExperienceResultTooLargeException("Response exceeds the allowed size.");
        }

        var low = 1;
        var high = candidates.Count - 1;
        while (low < high)
        {
            var middle = low + (high - low + 1) / 2;
            if (FitsResultBudget(envelopeForCount(middle)))
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return low;
    }

    private static bool FitsResultBudget(IpcResponseEnvelope response) =>
        JsonSerializer.SerializeToUtf8Bytes(response, ContractJson.Options).Length <=
        Protocol.MaxResultBytes;

    private static IpcResponseEnvelope EnsureExperienceFits(
        IpcRequestEnvelope request,
        IpcResponseEnvelope response) =>
        response.Status == "ok" && !FitsResultBudget(response)
            ? Error(request, Protocol.ResultTooLarge, "Response exceeds the allowed size.")
            : response;

    private static IpcResponseEnvelope BuildExperienceListEnvelope(
        IpcRequestEnvelope request,
        IReadOnlyList<ExperienceHit> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new ExperienceListResult(
            candidates.Take(count).Select(ToExperienceSummary).ToArray(),
            tokenFor(count)));

    private static IpcResponseEnvelope BuildExperienceDecisionsEnvelope(
        IpcRequestEnvelope request,
        string experienceId,
        IReadOnlyList<ExperienceDecision> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new ExperienceDecisionsResult(
            experienceId,
            candidates.Take(count).Select(ToDecisionView).ToArray(),
            tokenFor(count)));

    private static IpcResponseEnvelope BuildExperienceFollowUpsEnvelope(
        IpcRequestEnvelope request,
        string experienceId,
        IReadOnlyList<FollowUp> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new ExperienceFollowUpsResult(
            experienceId,
            candidates.Take(count).Select(ToFollowUpView).ToArray(),
            tokenFor(count)));

    private static IpcResponseEnvelope BuildExperienceEntitiesEnvelope(
        IpcRequestEnvelope request,
        string experienceId,
        IReadOnlyList<ExperienceEntityLink> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new ExperienceEntitiesResult(
            experienceId,
            candidates.Take(count).Select(ToEntityLinkView).ToArray(),
            tokenFor(count)));

    private static IpcResponseEnvelope BuildExperienceArtifactsEnvelope(
        IpcRequestEnvelope request,
        string experienceId,
        IReadOnlyList<ExperienceArtifactLink> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new ExperienceArtifactsResult(
            experienceId,
            candidates.Take(count).Select(ToArtifactLinkView).ToArray(),
            tokenFor(count)));

    private static IpcResponseEnvelope BuildFollowUpListEnvelope(
        IpcRequestEnvelope request,
        IReadOnlyList<FollowUp> candidates,
        int count,
        Func<int, string?> tokenFor) =>
        Success(request, new FollowUpListResult(
            candidates.Take(count).Select(ToFollowUpView).ToArray(),
            tokenFor(count)));

    private static ExperienceSummary ToExperienceSummary(ExperienceHit hit) => new(
        hit.ExperienceId,
        hit.TaskId,
        hit.SessionId,
        hit.ScopeId,
        hit.Objective,
        hit.ObjectiveHash,
        ExperiencePolicy.ToWire(hit.Outcome),
        ExperiencePolicy.ToWire(hit.Status),
        ExperiencePolicy.Format(hit.CreatedUtc),
        hit.CompletedUtc is { } completed ? ExperiencePolicy.Format(completed) : null,
        hit.Importance,
        ExperiencePolicy.ToWire(hit.Sensitivity),
        hit.ContentHash);

    private static ExperienceDecisionView ToDecisionView(ExperienceDecision decision) => new(
        decision.DecisionId,
        decision.ExperienceId,
        decision.Summary,
        decision.Rationale,
        ExperiencePolicy.Format(decision.DecidedUtc));

    private static ExperienceEntityLinkView ToEntityLinkView(ExperienceEntityLink link) => new(
        link.ExperienceId,
        link.EntityId);

    private static ExperienceArtifactLinkView ToArtifactLinkView(ExperienceArtifactLink link) => new(
        link.ExperienceId,
        link.ArtifactId,
        ExperiencePolicy.ToWire(link.Role));

    private static FollowUpView ToFollowUpView(FollowUp followUp) => new(
        followUp.FollowUpId,
        followUp.ExperienceId,
        ExperiencePolicy.ToWire(followUp.SourceKind),
        followUp.SourceRef,
        followUp.ScopeId,
        followUp.Text,
        followUp.DueUtc is { } due ? ExperiencePolicy.Format(due) : null,
        followUp.Priority,
        ExperiencePolicy.ToWire(followUp.State),
        ExperiencePolicy.Format(followUp.CreatedUtc),
        ExperiencePolicy.Format(followUp.UpdatedUtc),
        followUp.DecidedBy,
        ExperiencePolicy.ComputeFollowUpVersion(followUp));

    private async Task<IpcResponseEnvelope> MemoryOperationAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (request.ProtocolVersion < 2)
        {
            return Error(request, Protocol.UnknownOperation,
                "Operation is not available for this protocol version.");
        }

        if (!MemoryEnabled)
        {
            return Error(request, Protocol.FeatureDisabled, "Memory is disabled.");
        }

        try
        {
            return request.Operation switch
            {
                Protocol.MemoryList => await MemoryListAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.MemoryGet => await MemoryGetAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.MemoryUpdate => await MemoryUpdateAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.MemoryConfirm => await MemoryConfirmAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.MemoryDelete => await MemoryDeleteAsync(request, cancellationToken).ConfigureAwait(false),
                Protocol.MemoryExport => await MemoryExportAsync(request, cancellationToken).ConfigureAwait(false),
                _ => Error(request, "invalid_request", "Operation is not supported.")
            };
        }
        catch (MemoryValidationException exception)
        {
            return Error(request, "invalid_request", exception.Message);
        }
        catch (MemoryNotFoundException)
        {
            return Error(request, Protocol.NotFound, "Memory was not found.");
        }
        catch (MemoryVersionConflictException)
        {
            return Error(request, Protocol.Conflict, "Memory changed since it was read.");
        }
        catch (MemoryOperationIdConflictException)
        {
            return Error(request, Protocol.OperationIdConflict,
                "operationId was already used for a different deletion.");
        }
        catch (MemoryConflictException)
        {
            return Error(request, Protocol.Conflict, "The requested change conflicts with memory state.");
        }
        catch (MemoryExportExistsException)
        {
            return Error(request, Protocol.Conflict, "The export file already exists.");
        }
        catch (MemoryExportTooLargeException)
        {
            return Error(request, Protocol.Conflict, "The export exceeds the bounded size limit.");
        }
    }

    private async Task<IpcResponseEnvelope> MemoryListAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryListRequest>(request.Payload, ["scopeId"],
                ["category", "status", "epistemicClass", "sensitivity", "createdFromUtc",
                 "createdToUtc", "limit", "continuationToken"], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ScopeId))
        {
            return Error(request, "invalid_request", "Memory-list payload is invalid.");
        }

        if (!TryOptional<MemoryCategory>(payload.Category, out var category) ||
            !TryOptional<MemoryStatus>(payload.Status, out var status) ||
            !TryOptional<EpistemicClass>(payload.EpistemicClass, out var epistemicClass) ||
            !TryOptional<MemorySensitivity>(payload.Sensitivity, out var sensitivity))
        {
            return Error(request, "invalid_request", "Memory-list filter is invalid.");
        }

        var query = new MemoryQuery
        {
            ScopeId = payload.ScopeId,
            Category = category,
            Status = status,
            EpistemicClass = epistemicClass,
            Sensitivity = sensitivity,
            CreatedFromUtc = payload.CreatedFromUtc,
            CreatedToUtc = payload.CreatedToUtc,
            Limit = payload.Limit ?? MemoryPolicy.DefaultListLimit,
            ContinuationToken = payload.ContinuationToken
        };
        var page = await memoryStore!.ListAsync(query, cancellationToken).ConfigureAwait(false);
        return Success(request, new MemoryListResult(
            page.Items.Select(ToSummary).ToArray(),
            page.ContinuationToken));
    }

    private async Task<IpcResponseEnvelope> MemoryGetAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryGetRequest>(request.Payload, ["scopeId", "memoryId"], [],
                out var payload) || payload is null ||
            string.IsNullOrWhiteSpace(payload.ScopeId) || string.IsNullOrWhiteSpace(payload.MemoryId))
        {
            return Error(request, "invalid_request", "Memory-get payload is invalid.");
        }

        var item = await memoryStore!.GetAsync(payload.MemoryId, payload.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        if (item is null)
        {
            return Error(request, Protocol.NotFound, "Memory was not found.");
        }

        return Success(request, await BuildViewAsync(item, cancellationToken).ConfigureAwait(false));
    }

    private async Task<IpcResponseEnvelope> MemoryUpdateAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryUpdateRequest>(request.Payload,
                ["scopeId", "memoryId", "expectedVersion", "content", "reasonCode"],
                ["subject", "predicate", "objectJson", "importance", "confidence", "sensitivity",
                 "retentionClass", "validFromUtc", "validToUtc", "epistemicClass"], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ScopeId) ||
            string.IsNullOrWhiteSpace(payload.MemoryId) || string.IsNullOrWhiteSpace(payload.ExpectedVersion) ||
            string.IsNullOrWhiteSpace(payload.Content) || string.IsNullOrWhiteSpace(payload.ReasonCode))
        {
            return Error(request, "invalid_request", "Memory-update payload is invalid.");
        }

        if (!TryOptional<MemorySensitivity>(payload.Sensitivity, out var sensitivity) ||
            !TryOptional<RetentionClass>(payload.RetentionClass, out var retention) ||
            !TryOptional<EpistemicClass>(payload.EpistemicClass, out var epistemicClass))
        {
            return Error(request, "invalid_request", "Memory-update field is invalid.");
        }

        var edit = new MemoryEdit
        {
            Content = payload.Content,
            ReasonCode = payload.ReasonCode,
            Subject = payload.Subject,
            Predicate = payload.Predicate,
            ObjectJson = payload.ObjectJson,
            Importance = payload.Importance,
            Confidence = payload.Confidence,
            Sensitivity = sensitivity,
            RetentionClass = retention,
            ValidFromUtc = payload.ValidFromUtc,
            ValidToUtc = payload.ValidToUtc,
            EpistemicClass = epistemicClass
        };
        var updated = await memoryStore!.UpdateAsync(payload.MemoryId, payload.ScopeId,
            payload.ExpectedVersion, edit, cancellationToken).ConfigureAwait(false);
        return Success(request, await BuildViewAsync(updated, cancellationToken).ConfigureAwait(false));
    }

    private async Task<IpcResponseEnvelope> MemoryConfirmAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryConfirmRequest>(request.Payload,
                ["scopeId", "memoryId", "newClass", "evidenceRef"], [], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ScopeId) ||
            string.IsNullOrWhiteSpace(payload.MemoryId) || string.IsNullOrWhiteSpace(payload.EvidenceRef) ||
            !MemoryPolicy.TryParseWire<EpistemicClass>(payload.NewClass, out var newClass))
        {
            return Error(request, "invalid_request", "Memory-confirm payload is invalid.");
        }

        var promoted = await memoryStore!.ConfirmAsync(payload.MemoryId, payload.ScopeId, newClass,
            payload.EvidenceRef, cancellationToken).ConfigureAwait(false);
        return Success(request, await BuildViewAsync(promoted, cancellationToken).ConfigureAwait(false));
    }

    private async Task<IpcResponseEnvelope> MemoryDeleteAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryDeleteRequest>(request.Payload,
                ["scopeId", "memoryId", "operationId", "mode", "reasonCode"], [], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ScopeId) ||
            string.IsNullOrWhiteSpace(payload.MemoryId) || string.IsNullOrWhiteSpace(payload.OperationId) ||
            string.IsNullOrWhiteSpace(payload.ReasonCode) ||
            !MemoryPolicy.TryParseWire<MemoryDeletionMode>(payload.Mode, out var mode))
        {
            return Error(request, "invalid_request", "Memory-delete payload is invalid.");
        }

        var result = await memoryStore!.DeleteAsync(payload.MemoryId, payload.ScopeId,
            payload.OperationId, mode, payload.ReasonCode, cancellationToken).ConfigureAwait(false);
        return Success(request, new MemoryDeleteIpcResult(result.MemoryId, result.TombstoneId,
            MemoryPolicy.ToWire(result.Mode), result.AlreadyDeleted));
    }

    private async Task<IpcResponseEnvelope> MemoryExportAsync(
        IpcRequestEnvelope request,
        CancellationToken cancellationToken)
    {
        if (!TryPayloadExact<MemoryExportIpcRequest>(request.Payload,
                ["scopeId", "destinationName"],
                ["format", "category", "status", "limit"], out var payload) ||
            payload is null || string.IsNullOrWhiteSpace(payload.ScopeId) ||
            string.IsNullOrWhiteSpace(payload.DestinationName) ||
            !string.Equals(payload.Format, "json", StringComparison.OrdinalIgnoreCase))
        {
            return Error(request, "invalid_request", "Memory-export payload is invalid.");
        }

        if (!TryOptional<MemoryCategory>(payload.Category, out var category) ||
            !TryOptional<MemoryStatus>(payload.Status, out var status))
        {
            return Error(request, "invalid_request", "Memory-export filter is invalid.");
        }

        var result = await memoryStore!.ExportAsync(new Rio.Memory.MemoryExportRequest
        {
            ScopeId = payload.ScopeId,
            DestinationName = payload.DestinationName,
            Category = category,
            Status = status,
            Limit = payload.Limit ?? 200
        }, cancellationToken).ConfigureAwait(false);
        return Success(request, new MemoryExportIpcResult(result.FileName, result.ItemCount,
            result.Truncated, result.CreatedUtc));
    }

    private async Task<MemoryGetResult> BuildViewAsync(MemoryItem item, CancellationToken cancellationToken)
    {
        var evidence = await memoryStore!.GetEvidenceAsync(item.MemoryId, item.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        var links = await memoryStore!.GetLinksAsync(item.MemoryId, item.ScopeId, cancellationToken)
            .ConfigureAwait(false);
        return new MemoryGetResult(
            item.MemoryId,
            item.ScopeId,
            MemoryPolicy.ToWire(item.Category),
            item.Subject,
            item.Predicate,
            item.ObjectJson,
            item.Content,
            item.Importance,
            item.Confidence,
            MemoryPolicy.ToWire(item.Sensitivity),
            MemoryPolicy.ToWire(item.EpistemicClass),
            MemoryPolicy.ToWire(item.Status),
            MemoryPolicy.ToWire(item.SourceState),
            FormatNullable(item.ValidFromUtc),
            FormatNullable(item.ValidToUtc),
            MemoryPolicy.Format(item.CreatedUtc),
            MemoryPolicy.Format(item.UpdatedUtc),
            MemoryPolicy.ToWire(item.RetentionClass),
            FormatNullable(item.ExpiresUtc),
            MemoryPolicy.ToWire(item.SourceKind),
            item.SourceRef,
            MemoryPolicy.ToWire(item.SourceTrust),
            item.SourceHash,
            MemoryPolicy.ToWire(item.ExtractionMethod),
            item.ModelRef,
            item.ContentHash,
            item.SupersedesMemoryId,
            item.DerivedStale,
            evidence.Select(row => new MemoryEvidenceView(
                row.EvidenceId,
                MemoryPolicy.ToWire(row.SourceKind),
                row.SourceRef,
                MemoryPolicy.ToWire(row.SourceTrust),
                FormatNullable(row.AssertedUtc),
                MemoryPolicy.Format(row.ObservedUtc),
                row.FragmentHash,
                row.Independent)).ToArray(),
            links.Select(link => new MemoryLinkView(
                link.LinkId,
                link.FromMemoryId,
                link.ToMemoryId,
                MemoryPolicy.ToWire(link.Kind),
                MemoryPolicy.Format(link.CreatedUtc))).ToArray());
    }

    private static MemorySummary ToSummary(MemoryItem item) => new(
        item.MemoryId,
        item.ScopeId,
        MemoryPolicy.ToWire(item.Category),
        item.Subject,
        item.Predicate,
        item.Importance,
        item.Confidence,
        MemoryPolicy.ToWire(item.Sensitivity),
        MemoryPolicy.ToWire(item.EpistemicClass),
        MemoryPolicy.ToWire(item.Status),
        MemoryPolicy.ToWire(item.SourceState),
        MemoryPolicy.Format(item.CreatedUtc),
        MemoryPolicy.Format(item.UpdatedUtc),
        MemoryPolicy.ToWire(item.RetentionClass),
        FormatNullable(item.ExpiresUtc),
        item.ContentHash,
        item.SupersedesMemoryId);

    private static string? FormatNullable(DateTimeOffset? value) =>
        value is { } date ? MemoryPolicy.Format(date) : null;

    private static bool TryOptional<T>(string? text, out T? value) where T : struct, Enum
    {
        if (text is null)
        {
            value = null;
            return true;
        }

        if (MemoryPolicy.TryParseWire<T>(text, out var parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }

    private static bool TryPayloadExact<T>(
        JsonElement payload,
        string[] required,
        string[] optional,
        out T? result)
    {
        result = default;
        try
        {
            if (payload.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var allowed = new HashSet<string>(required.Concat(optional), StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in payload.EnumerateObject())
            {
                if (!allowed.Contains(property.Name) || !seen.Add(property.Name))
                {
                    return false;
                }
            }

            if (!required.All(seen.Contains))
            {
                return false;
            }

            result = payload.Deserialize<T>(ContractJson.Options);
            return result is not null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryPayload<T>(JsonElement payload, string[] allowedFields, out T? result)
    {
        try
        {
            if (payload.ValueKind != JsonValueKind.Object)
            {
                result = default;
                return false;
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in payload.EnumerateObject())
            {
                if (!allowedFields.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name))
                {
                    result = default;
                    return false;
                }
            }

            if (!allowedFields.All(seen.Contains))
            {
                result = default;
                return false;
            }

            result = payload.Deserialize<T>(ContractJson.Options);
            return result is not null;
        }
        catch (JsonException)
        {
            result = default;
            return false;
        }
    }

    private static bool IsEmptyObject(JsonElement payload) =>
        payload.ValueKind == JsonValueKind.Object && !payload.EnumerateObject().Any();

    private static IpcResponseEnvelope Success<T>(IpcRequestEnvelope request, T result) =>
        new(request.ProtocolVersion, request.RequestId, "ok",
            JsonSerializer.SerializeToElement(result, ContractJson.Options), null);

    private static IpcResponseEnvelope Error(IpcRequestEnvelope request, string code, string message) =>
        new(request.ProtocolVersion, request.RequestId, "error", null, new IpcError(code, message));

    private static string StateName(TaskState state) => state switch
    {
        TaskState.CancelRequested => "cancel_requested",
        TaskState.AwaitingApproval => "awaiting_approval",
        _ => state.ToString().ToLowerInvariant()
    };
}

public sealed class TaskWorker(
    ITaskRepository repository,
    IModelProvider provider,
    IConfiguration configuration,
    ILogger<TaskWorker> logger,
    ExperienceRuntimeCoordinator? experience = null) : BackgroundService
{
    private readonly string _modelReference = configuration["Ollama:ModelReference"] ?? "qwen3.5:4b";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var task = await repository.TryClaimNextQueuedAsync(stoppingToken).ConfigureAwait(false);
                if (task is null)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), stoppingToken).ConfigureAwait(false);
                    continue;
                }

                await ProcessAsync(task, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Task worker iteration failed: {ErrorType}", exception.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ProcessAsync(TaskDocument task, CancellationToken hostToken)
    {
        using var taskCancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        using var watcherCancellation = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        var watcher = WatchCancellationAsync(task.TaskId, taskCancellation, watcherCancellation.Token);
        try
        {
            if (experience is not null)
            {
                await experience.MarkPendingAsync(task.TaskId, CancellationToken.None).ConfigureAwait(false);
            }

            var service = new ReasoningService(provider, _modelReference);
            var deadline = DateTimeOffset.UtcNow.AddSeconds(ReasoningLimits.MaxTaskSeconds);
            var (response, error) = await service.ProposeAsync(
                task.InputText, task.TaskId, deadline, taskCancellation.Token).ConfigureAwait(false);

            if (taskCancellation.IsCancellationRequested)
            {
                await CompleteTaskAsync(task.TaskId, TaskState.Canceled, null, null, hostToken).ConfigureAwait(false);
                return;
            }

            if (response is not null)
            {
                var json = SerializeResponse(response);
                if (Encoding.UTF8.GetByteCount(json) > ReasoningLimits.MaxOutputBytes)
                {
                    await CompleteTaskAsync(task.TaskId, TaskState.Failed, null,
                        new IpcError("model_output_invalid", "Normalized response exceeded the output limit."), hostToken)
                        .ConfigureAwait(false);
                    return;
                }

                using var document = JsonDocument.Parse(json);
                await CompleteTaskAsync(task.TaskId, TaskState.Succeeded,
                    document.RootElement.Clone(), null, hostToken).ConfigureAwait(false);
                return;
            }

            await CompleteTaskAsync(task.TaskId,
                error?.Code == "provider_timeout" ? TaskState.Failed : TaskState.Failed,
                null, error ?? new IpcError("provider_error", "Model provider failed."), hostToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!hostToken.IsCancellationRequested)
        {
            await CompleteTaskAsync(task.TaskId, TaskState.Canceled, null, null, hostToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested)
        {
            // Shutdown leaves the durable task nonterminal; startup recovery classifies it as interrupted.
        }
        catch (Exception exception)
        {
            logger.LogError("Task {TaskId} failed: {ErrorType}", task.TaskId, exception.GetType().Name);
            await CompleteTaskAsync(task.TaskId, TaskState.Failed, null,
                new IpcError("internal_error", "Task processing failed."), hostToken).ConfigureAwait(false);
        }
        finally
        {
            watcherCancellation.Cancel();
            try
            {
                await watcher.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private async Task CompleteTaskAsync(
        string taskId,
        TaskState terminalState,
        JsonElement? result,
        IpcError? error,
        CancellationToken hostToken)
    {
        var completed = await repository.CompleteAsync(
            taskId, terminalState, result, error, hostToken).ConfigureAwait(false);
        if (experience is not null)
        {
            await experience.RecordTerminalTaskAsync(completed, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task WatchCancellationAsync(string taskId, CancellationTokenSource taskCancellation, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);
            var current = await repository.GetTaskAsync(taskId, token).ConfigureAwait(false);
            if (current is null || current.CancellationRequested || current.State == TaskState.CancelRequested)
            {
                taskCancellation.Cancel();
                return;
            }
        }
    }

    private static string SerializeResponse(ReasoningResponse response) => response switch
    {
        ClarificationResponse clarification => JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = clarification.Kind,
            summary = clarification.Summary,
            questions = clarification.Questions
        }),
        PlanProposalResponse plan => JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = plan.Kind,
            summary = plan.Summary,
            steps = plan.Steps.Select(step => new
            {
                stepId = step.StepId,
                description = step.Description,
                dependsOn = step.DependsOn,
                expectedOutcome = step.ExpectedOutcome
            })
        }, ContractJson.Options),
        _ => throw new InvalidOperationException("Unknown reasoning response type.")
    };
}
