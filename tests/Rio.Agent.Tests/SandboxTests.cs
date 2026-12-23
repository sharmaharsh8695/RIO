using System.Text.Json;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Xunit;

namespace Rio.Agent.Tests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class SandboxTests
{
    [Theory]
    [InlineData("/sandbox/../windows/System32/config")]
    [InlineData("/sandbox/./notes.txt")]
    [InlineData("/sandbox/a/../../b")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("sandbox/notes.txt")]
    [InlineData("/sandbox\\notes.txt")]
    public void PathsCannotEscapeTheSandboxScope(string path) =>
        Assert.False(SandboxWorkspace.TryNormalize(path, out _));

    [Theory]
    [InlineData("/sandbox", "/sandbox")]
    [InlineData("/sandbox/", "/sandbox")]
    [InlineData("/sandbox/notes.txt", "/sandbox/notes.txt")]
    public void InScopePathsAreNormalized(string path, string expected)
    {
        Assert.True(SandboxWorkspace.TryNormalize(path, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Fact]
    public void WorkspaceEnforcesScopeAndSupportsReversibleOperations()
    {
        var workspace = new SandboxWorkspace();
        Assert.True(workspace.TryRead("/sandbox/notes.txt", out _));
        Assert.False(workspace.Write("/sandbox", "no root writes"));

        Assert.True(workspace.Write("/sandbox/report.txt", "hello"));
        Assert.True(workspace.TryRead("/sandbox/report.txt", out var content));
        Assert.Equal("hello", content);
        Assert.Contains("/sandbox/report.txt", workspace.List("/sandbox"));

        Assert.True(workspace.Delete("/sandbox/report.txt"));
        Assert.False(workspace.Exists("/sandbox/report.txt"));
        Assert.False(workspace.Delete("/sandbox"));
    }

    [Fact]
    public async Task NotificationDraftIsNeverSent()
    {
        var adapters = SandboxCapabilityPack.CreateAdapters(new SandboxWorkspace());
        Assert.True(adapters.TryGet("notifications.draft", out var adapter));

        using var arguments = JsonDocument.Parse(
            """{"recipient":"person@example.invalid","body":"Reminder"}""");
        var result = await adapter.ExecuteAsync(
            new CapabilityInvocation("task", "step", "notifications.draft",
                arguments.RootElement.Clone(), 1),
            CancellationToken.None);

        Assert.Equal(CapabilityExecutionStatus.Succeeded, result.Status);
        Assert.False(result.Output!.Value.GetProperty("sent").GetBoolean());
        Assert.StartsWith("draft-", result.Output.Value.GetProperty("draftId").GetString(),
            StringComparison.Ordinal);
    }
}
