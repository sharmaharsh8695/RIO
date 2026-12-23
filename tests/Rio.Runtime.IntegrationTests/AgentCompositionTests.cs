using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Rio.Agent;
using Rio.Contracts;
using Rio.Core;
using Rio.Persistence;
using Rio.Providers.Ollama;
using Rio.Runtime;
using Xunit;

namespace Rio.Runtime.IntegrationTests;

[Trait("Layer", "1-DeterministicRuntime")]
public sealed class AgentCompositionTests
{
    [Fact]
    public void EnabledAgentModeResolvesEveryRuntimeComponent()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Agent:Enabled"] = "true",
                ["Agent:StepTimeoutSeconds"] = "5"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IModelProvider>(new DisabledProvider());
        services.AddSingleton<ITaskRepository>(new UnusedRepository());
        services.AddSingleton(new SqliteDatabase(
            Path.Combine(Path.GetTempPath(), $"rio-agent-composition-{Guid.NewGuid():N}", "state.db")));
        services.AddSingleton(new OllamaOptions { Enabled = false });

        var registration = services.AddRioAgent(
            configuration, new OllamaOptions { Enabled = false, ModelReference = "test-model" });
        services.AddHostedService<AgentTaskWorker>();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        Assert.True(registration.IsEnabled);
        Assert.Equal(5, registration.Execution.StepTimeoutSeconds);
        Assert.NotNull(provider.GetRequiredService<IAgentOrchestrator>());
        Assert.NotNull(provider.GetRequiredService<IAgentPlanner>());
        Assert.Contains(provider.GetServices<IHostedService>(), service => service is AgentTaskWorker);
        Assert.IsType<NoApprovalGate>(provider.GetRequiredService<IApprovalGate>());
        Assert.IsType<DeterministicPolicyEvaluator>(provider.GetRequiredService<IPolicyEvaluator>());
    }

    [Fact]
    public void AgentModeIsDisabledWithSafeDefaults()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();

        var registration = services.AddRioAgent(
            configuration, new OllamaOptions { Enabled = false });

        Assert.False(registration.IsEnabled);
        Assert.True(registration.Policy.AutoApproveReversibleLocal);
        Assert.False(registration.Policy.AllowPrivilegedDestructive);
        Assert.Equal(2, registration.Execution.MaxAttemptsPerStep);
        Assert.Equal(8, registration.Execution.Limits.MaxSteps);
        Assert.Equal(5, registration.Execution.Limits.MaxDepth);
    }

    private sealed class DisabledProvider : IModelProvider
    {
        public Task<ModelHealth> GetHealthAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ModelHealth(ModelProviderHealth.Disabled));

        public Task<ModelGeneration> GenerateAsync(ModelRequest request, CancellationToken cancellationToken) =>
            Task.FromResult(ModelGeneration.Failure("provider_unavailable", "Disabled."));
    }

    private sealed class UnusedRepository : ITaskRepository
    {
        public Task<CreateSubmissionResult> CreateSubmissionAsync(
            string clientSubmissionId, string inputText, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<TaskDocument?> GetTaskAsync(string taskId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<TaskDocument?> TryClaimNextQueuedAsync(CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<TaskDocument?> RequestCancellationAsync(string taskId, CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task<TaskDocument> CompleteAsync(
            string taskId,
            TaskState terminalState,
            System.Text.Json.JsonElement? result,
            IpcError? error,
            CancellationToken cancellationToken) =>
            throw new NotImplementedException();

        public Task RecoverAfterUncleanShutdownAsync(CancellationToken cancellationToken) =>
            throw new NotImplementedException();
    }
}
