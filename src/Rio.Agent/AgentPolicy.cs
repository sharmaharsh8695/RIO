namespace Rio.Agent;

public sealed record AgentPolicyOptions
{
    /// <summary>
    /// Narrow pre-authorization for reversible local changes. This never covers
    /// consequential external or privileged/destructive capabilities.
    /// </summary>
    public bool AutoApproveReversibleLocal { get; init; } = true;

    /// <summary>
    /// Privileged/destructive actions are denied by default even if an approval gate exists.
    /// A later phase must explicitly enable this and provide a real approval channel.
    /// </summary>
    public bool AllowPrivilegedDestructive { get; init; }
}

public sealed class DeterministicPolicyEvaluator(AgentPolicyOptions options) : IPolicyEvaluator
{
    public PolicyOutcome Evaluate(CapabilityDescriptor descriptor, System.Text.Json.JsonElement arguments) =>
        descriptor.Risk switch
        {
            RiskClass.ReadOnly => new PolicyOutcome(PolicyDecision.Allow, "read_only"),
            RiskClass.ReversibleLocal => options.AutoApproveReversibleLocal
                ? new PolicyOutcome(PolicyDecision.Allow, "reversible_local_preauthorized")
                : new PolicyOutcome(PolicyDecision.RequireApproval, "reversible_local_requires_approval"),
            RiskClass.ConsequentialExternal =>
                new PolicyOutcome(PolicyDecision.RequireApproval, "consequential_external_requires_approval"),
            RiskClass.PrivilegedDestructive => options.AllowPrivilegedDestructive
                ? new PolicyOutcome(PolicyDecision.RequireApproval, "privileged_requires_exact_approval")
                : new PolicyOutcome(PolicyDecision.Deny, "privileged_denied_by_default"),
            _ => new PolicyOutcome(PolicyDecision.Deny, "unknown_risk_class")
        };
}
