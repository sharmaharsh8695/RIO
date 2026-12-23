using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Rio.Agent;
using Rio.Capabilities.Sandbox;
using Rio.Contracts;
using Rio.Persistence;
using Rio.Providers.Ollama;

namespace Rio.Runtime;

public sealed record AgentRuntimeRegistration(
    bool IsEnabled,
    AgentPolicyOptions Policy,
    AgentExecutionOptions Execution);

/// <summary>
/// Composition root for agent mode. Registration is explicit so a test can verify that the
/// planner, policy, capability pack, store and orchestrator can all be resolved before the
/// optional worker is enabled. Model selection stays in configuration; no model-specific
/// logic is registered here.
/// </summary>
public static class AgentServiceCollectionExtensions
{
    public static AgentRuntimeRegistration AddRioAgent(
        this IServiceCollection services,
        IConfiguration configuration,
        OllamaOptions ollamaOptions)
    {
        var registration = new AgentRuntimeRegistration(
            configuration.GetValue<bool>("Agent:Enabled"),
            new AgentPolicyOptions
            {
                AutoApproveReversibleLocal = configuration.GetValue("Agent:AutoApproveReversibleLocal", true),
                AllowPrivilegedDestructive = configuration.GetValue("Agent:AllowPrivilegedDestructive", false)
            },
            new AgentExecutionOptions
            {
                MaxAttemptsPerStep = configuration.GetValue("Agent:MaxAttemptsPerStep", 2),
                StepTimeoutSeconds = configuration.GetValue("Agent:StepTimeoutSeconds", 10),
                Limits = new AgentPlanLimits
                {
                    MaxSteps = configuration.GetValue("Agent:MaxSteps", 8),
                    MaxDepth = configuration.GetValue("Agent:MaxDepth", 5)
                }
            });

        services.AddSingleton(registration.Policy);
        services.AddSingleton(registration.Execution);
        services.AddSingleton<IAgentClock, SystemAgentClock>();
        services.AddSingleton<SandboxWorkspace>();
        services.AddSingleton<ICapabilityRegistry>(_ => SandboxCapabilityPack.CreateRegistry());
        services.AddSingleton<ICapabilityAdapterRegistry>(provider =>
            SandboxCapabilityPack.CreateAdapters(provider.GetRequiredService<SandboxWorkspace>()));
        services.AddSingleton<IVerifierRegistry>(provider =>
            SandboxCapabilityPack.CreateVerifiers(provider.GetRequiredService<SandboxWorkspace>()));
        services.AddSingleton<IPolicyEvaluator, DeterministicPolicyEvaluator>();
        services.AddSingleton<IApprovalGate, NoApprovalGate>();
        services.AddSingleton<IAgentExecutionStore, SqliteAgentExecutionStore>();
        services.AddSingleton<IAgentPlanner>(provider =>
            new ModelAgentPlanner(
                provider.GetRequiredService<IModelProvider>(),
                ollamaOptions.ModelReference,
                provider.GetRequiredService<ICapabilityRegistry>(),
                registration.Execution.Limits));
        services.AddSingleton<IAgentOrchestrator, AgentOrchestrator>();
        return registration;
    }
}
