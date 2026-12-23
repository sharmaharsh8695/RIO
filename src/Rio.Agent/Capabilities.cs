using System.Text.Json;

namespace Rio.Agent;

public enum CapabilityValueKind
{
    String,
    Integer,
    Boolean
}

/// <summary>
/// One strictly validated argument declared by a capability descriptor. There is no
/// free-form schema language and no arbitrary code: the runtime only accepts the small
/// set of shapes it can validate deterministically.
/// </summary>
public sealed record CapabilityArgument(
    string Name,
    CapabilityValueKind Kind,
    bool Required = true,
    int MaxLength = 1_024,
    string? Pattern = null,
    IReadOnlyList<string>? AllowedValues = null);

public sealed record CapabilityDescriptor(
    string Id,
    int Version,
    string Description,
    RiskClass Risk,
    bool HasSideEffects,
    bool RequiresVerification,
    IReadOnlyList<CapabilityArgument> Arguments);

public interface ICapabilityRegistry
{
    IReadOnlyList<CapabilityDescriptor> Descriptors { get; }

    bool TryGet(string capabilityId, out CapabilityDescriptor descriptor);
}

public sealed class CapabilityRegistry : ICapabilityRegistry
{
    private readonly Dictionary<string, CapabilityDescriptor> _byId;

    public CapabilityRegistry(IEnumerable<CapabilityDescriptor> descriptors)
    {
        Descriptors = descriptors.ToList();
        _byId = new Dictionary<string, CapabilityDescriptor>(StringComparer.Ordinal);
        foreach (var descriptor in Descriptors)
        {
            if (string.IsNullOrWhiteSpace(descriptor.Id) || !_byId.TryAdd(descriptor.Id, descriptor))
            {
                throw new ArgumentException(
                    "Capability descriptors must have unique, non-empty identifiers.",
                    nameof(descriptors));
            }
        }
    }

    public IReadOnlyList<CapabilityDescriptor> Descriptors { get; }

    public bool TryGet(string capabilityId, out CapabilityDescriptor descriptor) =>
        _byId.TryGetValue(capabilityId, out descriptor!);
}

public interface ICapabilityAdapter
{
    string CapabilityId { get; }

    Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken);
}

public interface ICapabilityAdapterRegistry
{
    bool TryGet(string capabilityId, out ICapabilityAdapter adapter);
}

public sealed class CapabilityAdapterRegistry : ICapabilityAdapterRegistry
{
    private readonly Dictionary<string, ICapabilityAdapter> _byId;

    public CapabilityAdapterRegistry(IEnumerable<ICapabilityAdapter> adapters)
    {
        _byId = new Dictionary<string, ICapabilityAdapter>(StringComparer.Ordinal);
        foreach (var adapter in adapters)
        {
            if (string.IsNullOrWhiteSpace(adapter.CapabilityId) || !_byId.TryAdd(adapter.CapabilityId, adapter))
            {
                throw new ArgumentException(
                    "Capability adapters must have unique, non-empty identifiers.",
                    nameof(adapters));
            }
        }
    }

    public bool TryGet(string capabilityId, out ICapabilityAdapter adapter) =>
        _byId.TryGetValue(capabilityId, out adapter!);
}

public sealed record CapabilityInvocation(
    string TaskId,
    string StepId,
    string CapabilityId,
    JsonElement Arguments,
    int AttemptNumber);

public enum CapabilityExecutionStatus
{
    Succeeded,
    Failed,
    Timeout,
    Denied,
    OutcomeUnknown
}

public sealed record CapabilityExecutionResult(
    CapabilityExecutionStatus Status,
    JsonElement? Output,
    string? ErrorCode,
    string? ErrorMessage,
    bool Retryable)
{
    public static CapabilityExecutionResult Succeeded(JsonElement? output = null) =>
        new(CapabilityExecutionStatus.Succeeded, output, null, null, false);

    public static CapabilityExecutionResult Failed(string code, string message, bool retryable = false) =>
        new(CapabilityExecutionStatus.Failed, null, code, message, retryable);

    public static CapabilityExecutionResult TimedOut(string code, string message) =>
        new(CapabilityExecutionStatus.Timeout, null, code, message, false);

    public static CapabilityExecutionResult OutcomeUnknown(string code, string message) =>
        new(CapabilityExecutionStatus.OutcomeUnknown, null, code, message, false);

    public static CapabilityExecutionResult Denied(string code, string message) =>
        new(CapabilityExecutionStatus.Denied, null, code, message, false);
}

public enum VerificationStatus
{
    Verified,
    Failed,
    Unavailable
}

public sealed record VerificationResult(VerificationStatus Status, string? ErrorCode, string? Detail)
{
    public static VerificationResult Verified() => new(VerificationStatus.Verified, null, null);

    public static VerificationResult Failed(string code, string detail) =>
        new(VerificationStatus.Failed, code, detail);

    public static VerificationResult Unavailable(string detail) =>
        new(VerificationStatus.Unavailable, "verification_unavailable", detail);
}

public interface IStepVerifier
{
    string CapabilityId { get; }

    Task<VerificationResult> VerifyAsync(
        CapabilityInvocation invocation,
        CapabilityExecutionResult result,
        CancellationToken cancellationToken);
}

public interface IVerifierRegistry
{
    bool TryGet(string capabilityId, out IStepVerifier verifier);
}

public sealed class VerifierRegistry : IVerifierRegistry
{
    private readonly Dictionary<string, IStepVerifier> _byId;

    public VerifierRegistry(IEnumerable<IStepVerifier> verifiers)
    {
        _byId = new Dictionary<string, IStepVerifier>(StringComparer.Ordinal);
        foreach (var verifier in verifiers)
        {
            if (string.IsNullOrWhiteSpace(verifier.CapabilityId) || !_byId.TryAdd(verifier.CapabilityId, verifier))
            {
                throw new ArgumentException(
                    "Verifiers must have unique, non-empty identifiers.",
                    nameof(verifiers));
            }
        }
    }

    public bool TryGet(string capabilityId, out IStepVerifier verifier) =>
        _byId.TryGetValue(capabilityId, out verifier!);
}
