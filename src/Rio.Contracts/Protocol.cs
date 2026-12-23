using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rio.Contracts;

public static class Protocol
{
    /// <summary>The current protocol line. v1 remains supported for all four original operations.</summary>
    public const int Version = 2;
    public const int MinSupportedVersion = 1;
    public const int MaxSupportedVersion = 2;
    public const int MaxFrameBytes = 65_536;
    public const int MaxTextBytes = 16_384;
    public const int MaxResultBytes = 32_768;
    public const int MaxDeadlineSeconds = 10;
    public const string PipeName = "rio-runtime-v1";

    public const string Health = "health";
    public const string SubmitText = "submit-text";
    public const string GetTask = "get-task";
    public const string CancelTask = "cancel-task";

    public const string MemoryList = "memory-list";
    public const string MemoryGet = "memory-get";
    public const string MemoryUpdate = "memory-update";
    public const string MemoryConfirm = "memory-confirm";
    public const string MemoryDelete = "memory-delete";
    public const string MemoryExport = "memory-export";

    public const string ExperienceList = "experience-list";
    public const string ExperienceGet = "experience-get";
    public const string ExperienceDelete = "experience-delete";
    public const string FollowUpList = "followup-list";
    public const string FollowUpUpdate = "followup-update";
    public const string ExperienceCorrect = "experience-correct";

    public const string UnsupportedProtocol = "unsupported_protocol";
    public const string MigrationRequired = "migration_required";
    public const string UnknownOperation = "unknown_operation";
    public const string FeatureDisabled = "feature_disabled";
    public const string ScopeDenied = "scope_denied";
    public const string NotFound = "not_found";
    public const string Conflict = "conflict";
    public const string OperationIdConflict = "operation_id_conflict";
    public const string CredentialLikeInput = "credential_like_input";
    public const string ResultTooLarge = "result_too_large";

    /// <summary>
    /// The four v1 operations. They remain available on every supported protocol line and are the
    /// only operations a v1 request may use.
    /// </summary>
    public static IReadOnlyList<string> SupportedOperations { get; } =
        [Health, SubmitText, GetTask, CancelTask];

    /// <summary>M1a memory operations. They are additive to v2 and never visible to a v1 request.</summary>
    public static IReadOnlyList<string> MemoryOperations { get; } =
        [MemoryList, MemoryGet, MemoryUpdate, MemoryConfirm, MemoryDelete, MemoryExport];

    /// <summary>M1b Stage 4 experience operations. They are additive to v2 and never visible to v1.</summary>
    public static IReadOnlyList<string> ExperienceOperations { get; } =
        [ExperienceList, ExperienceGet, ExperienceDelete, FollowUpList, FollowUpUpdate, ExperienceCorrect];

    public static bool IsSupportedVersion(int version) =>
        version is >= MinSupportedVersion and <= MaxSupportedVersion;

    public static bool IsMemoryOperation(string operation) =>
        MemoryOperations.Contains(operation, StringComparer.Ordinal);

    public static bool IsExperienceOperation(string operation) =>
        ExperienceOperations.Contains(operation, StringComparer.Ordinal);

    /// <summary>
    /// Operations advertised by <c>health</c> for the caller's negotiated version. Memory and
    /// experience operations are only advertised when their feature is enabled.
    /// </summary>
    public static IReadOnlyList<string> GetSupportedOperations(
        int protocolVersion,
        bool memoryEnabled,
        bool experienceEnabled = false)
    {
        if (protocolVersion < 2 || !memoryEnabled && !experienceEnabled)
        {
            return SupportedOperations;
        }

        var operations = new List<string>(SupportedOperations);
        if (memoryEnabled)
        {
            operations.AddRange(MemoryOperations);
        }

        if (experienceEnabled)
        {
            operations.AddRange(ExperienceOperations);
        }

        return operations;
    }
}

public sealed record IpcRequestEnvelope(
    int ProtocolVersion,
    string RequestId,
    string Operation,
    JsonElement Payload,
    DateTimeOffset DeadlineUtc);

public sealed record IpcResponseEnvelope(
    int ProtocolVersion,
    string RequestId,
    string Status,
    JsonElement? Result,
    IpcError? Error);

public sealed record IpcError(string Code, string Message, bool Retryable = false);

public sealed record HealthRequest;
public sealed record HealthResult(
    string State,
    string RuntimeVersion,
    string Storage,
    string ModelProvider,
    int ProtocolVersion = Protocol.Version,
    IReadOnlyList<string>? SupportedOperations = null);

public sealed record SubmitTextRequest(string ClientSubmissionId, string Text);
public sealed record SubmitTextResult(string TaskId, string TaskState);

public sealed record GetTaskRequest(string TaskId);
public sealed record TaskView(
    string TaskId,
    string TaskState,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    JsonElement? Result,
    IpcError? Error);

public sealed record CancelTaskRequest(string TaskId);
public sealed record CancelTaskResult(string TaskId, string Cancellation);

public interface IRioRequestHandler
{
    Task<IpcResponseEnvelope> HandleAsync(IpcRequestEnvelope request, CancellationToken cancellationToken);
}

public enum ModelProviderHealth
{
    NotChecked,
    Reachable,
    Unavailable,
    Disabled
}

public sealed record ModelHealth(ModelProviderHealth State, string? Detail = null);

public sealed record ModelMessage(string Role, string Content, string Trust = "trusted");

public sealed record ModelRequest(
    string RequestId,
    string ModelReference,
    IReadOnlyList<ModelMessage> Messages,
    string OutputSchema,
    int MaxOutputBytes,
    DateTimeOffset DeadlineUtc);

public sealed record ModelGeneration(string? Content, IpcError? Error)
{
    public bool IsSuccess => Content is not null && Error is null;

    public static ModelGeneration Success(string content) => new(content, null);
    public static ModelGeneration Failure(string code, string message, bool retryable = false) =>
        new(null, new IpcError(code, message, retryable));
}

public interface IModelProvider
{
    Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken);
    Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken);
}

public static class ContractJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
}
