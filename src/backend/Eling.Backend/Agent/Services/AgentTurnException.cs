namespace Eling.Backend.Agent.Services;

/// <summary>A turn that cannot run until the user changes something. The code tells the client what to offer.</summary>
public sealed class AgentTurnException(string message, string? code = null) : InvalidOperationException(message)
{
    public string? Code { get; } = code;
}
