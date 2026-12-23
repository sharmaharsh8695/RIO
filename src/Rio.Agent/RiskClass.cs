namespace Rio.Agent;

/// <summary>
/// Deterministic risk classification. The model never chooses or changes a risk class;
/// descriptors are application-controlled and bind each capability to one of these values.
/// </summary>
public enum RiskClass
{
    ReadOnly = 0,
    ReversibleLocal = 1,
    ConsequentialExternal = 2,
    PrivilegedDestructive = 3
}
