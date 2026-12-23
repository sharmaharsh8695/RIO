using System.Text.Json;
using Rio.Agent;

namespace Rio.Capabilities.Sandbox;

/// <summary>
/// Deterministic, in-memory capability pack. These adapters are real implementations of a
/// scoped sandbox, not production filesystem or messaging integrations. They are registered
/// exactly like future reviewed adapters, so the registry, policy, approval, execution and
/// verification path can be tested end to end.
/// </summary>
public static class SandboxCapabilityPack
{
    private const string PathPattern = "^/sandbox(?:/(?!\\.{1,2}(?:/|$))[A-Za-z0-9._-]+)*/?$";

    private static readonly CapabilityArgument PathArgument =
        new("path", CapabilityValueKind.String, Required: true, MaxLength: 256, Pattern: PathPattern);

    public static IReadOnlyList<CapabilityDescriptor> Descriptors { get; } =
    [
        new CapabilityDescriptor(
            "workspace.list", 1, "List files inside the /sandbox workspace.",
            RiskClass.ReadOnly, HasSideEffects: false, RequiresVerification: false,
            [PathArgument]),
        new CapabilityDescriptor(
            "workspace.read", 1, "Read one file inside the /sandbox workspace.",
            RiskClass.ReadOnly, HasSideEffects: false, RequiresVerification: false,
            [PathArgument]),
        new CapabilityDescriptor(
            "workspace.write", 1, "Write one file inside the /sandbox workspace.",
            RiskClass.ReversibleLocal, HasSideEffects: true, RequiresVerification: true,
            [PathArgument, new CapabilityArgument("content", CapabilityValueKind.String, Required: true, MaxLength: 4_096)]),
        new CapabilityDescriptor(
            "workspace.delete", 1, "Delete one file inside the /sandbox workspace.",
            RiskClass.PrivilegedDestructive, HasSideEffects: true, RequiresVerification: true,
            [PathArgument]),
        new CapabilityDescriptor(
            "notifications.draft", 1, "Prepare a local notification draft. It is never sent.",
            RiskClass.ReversibleLocal, HasSideEffects: false, RequiresVerification: false,
            [
                new CapabilityArgument("recipient", CapabilityValueKind.String, Required: true, MaxLength: 200),
                new CapabilityArgument("body", CapabilityValueKind.String, Required: true, MaxLength: 4_000)
            ])
    ];

    public static ICapabilityRegistry CreateRegistry() => new CapabilityRegistry(Descriptors);

    public static ICapabilityAdapterRegistry CreateAdapters(SandboxWorkspace workspace) =>
        new CapabilityAdapterRegistry(
        [
            new ListDirectoryAdapter(workspace),
            new ReadFileAdapter(workspace),
            new WriteFileAdapter(workspace),
            new DeleteFileAdapter(workspace),
            new DraftNotificationAdapter()
        ]);

    public static IVerifierRegistry CreateVerifiers(SandboxWorkspace workspace) =>
        new VerifierRegistry(
        [
            new WriteFileVerifier(workspace),
            new DeleteFileVerifier(workspace)
        ]);

    internal static bool TryGetPath(CapabilityInvocation invocation, out string path, out CapabilityExecutionResult? error)
    {
        path = string.Empty;
        error = null;
        if (!invocation.Arguments.TryGetProperty("path", out var element) ||
            element.ValueKind != JsonValueKind.String ||
            !SandboxWorkspace.TryNormalize(element.GetString(), out path))
        {
            error = CapabilityExecutionResult.Denied(
                "path_outside_sandbox", "The requested path is outside the sandbox scope.");
            return false;
        }

        return true;
    }
}

internal sealed class ListDirectoryAdapter(SandboxWorkspace workspace) : ICapabilityAdapter
{
    public string CapabilityId => "workspace.list";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out var error))
        {
            return Task.FromResult(error!);
        }

        var files = workspace.List(path);
        return Task.FromResult(CapabilityExecutionResult.Succeeded(
            JsonSerializer.SerializeToElement(new { path, files })));
    }
}

internal sealed class ReadFileAdapter(SandboxWorkspace workspace) : ICapabilityAdapter
{
    public string CapabilityId => "workspace.read";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out var error))
        {
            return Task.FromResult(error!);
        }

        return Task.FromResult(workspace.TryRead(path, out var content)
            ? CapabilityExecutionResult.Succeeded(JsonSerializer.SerializeToElement(new { path, content }))
            : CapabilityExecutionResult.Failed("not_found", "The requested file was not present."));
    }
}

internal sealed class WriteFileAdapter(SandboxWorkspace workspace) : ICapabilityAdapter
{
    public string CapabilityId => "workspace.write";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out var error))
        {
            return Task.FromResult(error!);
        }

        if (!invocation.Arguments.TryGetProperty("content", out var contentElement) ||
            contentElement.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(CapabilityExecutionResult.Failed(
                "invalid_arguments", "The content argument was missing or invalid."));
        }

        var content = contentElement.GetString() ?? string.Empty;
        return Task.FromResult(workspace.Write(path, content)
            ? CapabilityExecutionResult.Succeeded(JsonSerializer.SerializeToElement(
                new { path, bytes = System.Text.Encoding.UTF8.GetByteCount(content) }))
            : CapabilityExecutionResult.Denied("path_outside_sandbox", "The requested path is outside the sandbox scope."));
    }
}

internal sealed class DeleteFileAdapter(SandboxWorkspace workspace) : ICapabilityAdapter
{
    public string CapabilityId => "workspace.delete";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out var error))
        {
            return Task.FromResult(error!);
        }

        return Task.FromResult(workspace.Delete(path)
            ? CapabilityExecutionResult.Succeeded(JsonSerializer.SerializeToElement(new { path, deleted = true }))
            : CapabilityExecutionResult.Failed("not_found", "The requested file was not present."));
    }
}

internal sealed class DraftNotificationAdapter : ICapabilityAdapter
{
    public string CapabilityId => "notifications.draft";

    public Task<CapabilityExecutionResult> ExecuteAsync(
        CapabilityInvocation invocation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!invocation.Arguments.TryGetProperty("recipient", out var recipientElement) ||
            recipientElement.ValueKind != JsonValueKind.String ||
            !invocation.Arguments.TryGetProperty("body", out var bodyElement) ||
            bodyElement.ValueKind != JsonValueKind.String)
        {
            return Task.FromResult(CapabilityExecutionResult.Failed(
                "invalid_arguments", "The notification draft arguments were invalid."));
        }

        var recipient = recipientElement.GetString() ?? string.Empty;
        return Task.FromResult(CapabilityExecutionResult.Succeeded(
            JsonSerializer.SerializeToElement(new
            {
                draftId = "draft-" + Guid.NewGuid().ToString("N"),
                recipient,
                sent = false
            })));
    }
}

internal sealed class WriteFileVerifier(SandboxWorkspace workspace) : IStepVerifier
{
    public string CapabilityId => "workspace.write";

    public Task<VerificationResult> VerifyAsync(
        CapabilityInvocation invocation,
        CapabilityExecutionResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out _))
        {
            return Task.FromResult(VerificationResult.Failed(
                "path_outside_sandbox", "The requested path is outside the sandbox scope."));
        }

        if (!workspace.TryRead(path, out var actual))
        {
            return Task.FromResult(VerificationResult.Failed(
                "file_missing", "The written file was not present during verification."));
        }

        var expected = invocation.Arguments.TryGetProperty("content", out var contentElement) &&
            contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString() ?? string.Empty
            : string.Empty;
        return Task.FromResult(string.Equals(actual, expected, StringComparison.Ordinal)
            ? VerificationResult.Verified()
            : VerificationResult.Failed("content_mismatch", "The written content did not match the requested content."));
    }
}

internal sealed class DeleteFileVerifier(SandboxWorkspace workspace) : IStepVerifier
{
    public string CapabilityId => "workspace.delete";

    public Task<VerificationResult> VerifyAsync(
        CapabilityInvocation invocation,
        CapabilityExecutionResult result,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SandboxCapabilityPack.TryGetPath(invocation, out var path, out _))
        {
            return Task.FromResult(VerificationResult.Failed(
                "path_outside_sandbox", "The requested path is outside the sandbox scope."));
        }

        return Task.FromResult(workspace.Exists(path)
            ? VerificationResult.Failed("file_still_present", "The file was still present after deletion.")
            : VerificationResult.Verified());
    }
}
