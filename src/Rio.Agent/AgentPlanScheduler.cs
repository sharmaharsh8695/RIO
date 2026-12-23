namespace Rio.Agent;

/// <summary>
/// Stable topological ordering. Dependency validity and cycles are rejected by
/// <see cref="AgentPlanValidator"/> before execution; this class is a deterministic
/// scheduler for an already validated plan.
/// </summary>
public static class AgentPlanScheduler
{
    public static IReadOnlyList<AgentPlanStep> Order(AgentPlan plan)
    {
        var index = plan.Steps
            .Select((step, position) => (step, position))
            .ToDictionary(item => item.step.StepId, item => item.position, StringComparer.Ordinal);
        var indegree = plan.Steps.ToDictionary(
            step => step.StepId, step => step.DependsOn.Count, StringComparer.Ordinal);
        var dependents = plan.Steps.ToDictionary(
            step => step.StepId,
            _ => new List<string>(),
            StringComparer.Ordinal);

        foreach (var step in plan.Steps)
        {
            foreach (var dependency in step.DependsOn)
            {
                dependents[dependency].Add(step.StepId);
            }
        }

        var ready = new SortedSet<int>(
            indegree.Where(pair => pair.Value == 0).Select(pair => index[pair.Key]));
        var order = new List<AgentPlanStep>(plan.Steps.Count);
        while (ready.Count > 0)
        {
            var position = ready.Min;
            ready.Remove(position);
            var step = plan.Steps[position];
            order.Add(step);

            foreach (var dependent in dependents[step.StepId])
            {
                indegree[dependent]--;
                if (indegree[dependent] == 0)
                {
                    ready.Add(index[dependent]);
                }
            }
        }

        if (order.Count != plan.Steps.Count)
        {
            throw new InvalidOperationException("Action plan contains a dependency cycle.");
        }

        return order;
    }
}
