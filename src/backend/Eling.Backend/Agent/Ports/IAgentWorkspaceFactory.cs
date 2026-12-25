namespace Eling.Backend.Agent.Ports;

public interface IAgentWorkspaceFactory
{
    /// <summary>Builds the services of one turn for <paramref name="root"/>, an existing absolute directory.</summary>
    AgentWorkspace Create(string root);
}
