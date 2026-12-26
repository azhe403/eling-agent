using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>Runs a turn with the Claude Code program instead of an API provider.</summary>
public interface IClaudeCodeEngine
{
    /// <summary>Returns the answer, which is stored by then, like everything else the turn did.</summary>
    /// <param name="turn">The turn, whose user message is already stored.</param>
    /// <param name="workspace">The services of the chat's folder.</param>
    /// <param name="message">The user's message.</param>
    /// <param name="isContinuation">The message is retried, and its earlier turn did not finish.</param>
    /// <param name="ct">Stops the turn.</param>
    Task<string> RunAsync(AgentTurn turn, AgentWorkspace workspace, string message, bool isContinuation, CancellationToken ct);
}
