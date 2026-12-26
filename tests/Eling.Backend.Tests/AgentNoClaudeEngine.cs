using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services;
using Eling.Backend.Agent.Services.Claude;

namespace Eling.Backend.Tests;

/// <summary>For tests about API providers, which must never reach Claude Code.</summary>
internal sealed class AgentNoClaudeEngine : IClaudeCodeEngine
{
    public Task<string> RunAsync(AgentTurn turn, AgentWorkspace workspace, string message, bool isContinuation, CancellationToken ct) =>
        throw new InvalidOperationException("Claude Code was started for an API provider.");
}
