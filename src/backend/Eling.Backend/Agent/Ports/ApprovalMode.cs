namespace Eling.Backend.Agent.Ports;

/// <summary>How a turn treats tools that need approval. Chosen by the user, never by the model.</summary>
public enum ApprovalMode
{
    Ask,
    Auto
}
