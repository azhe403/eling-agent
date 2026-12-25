namespace Eling.Backend.Agent.Ports;

public interface IAgentTool
{
    string Name { get; }
    string Description { get; }
    string ParametersJsonSchema { get; }

    /// <summary>
    /// What the user has to allow in <see cref="ApprovalMode.Ask"/> before this call runs, or null when
    /// it runs without asking. The default asks, so a tool that does not declare this never runs
    /// unattended. An exception also asks, except <see cref="Eling.Core.Exceptions.PathSandboxException"/>:
    /// that call cannot run, so the model gets the error.
    /// </summary>
    ValueTask<ToolApproval?> GetApprovalAsync(string argumentsJson, CancellationToken ct) =>
        new(new ToolApproval("This tool can change files or run commands.", Name));

    /// <summary>
    /// The same tool operating in <paramref name="workspace"/>. A tool that touches project files,
    /// memories or the index must override this; the default suits machine-wide tools only.
    /// </summary>
    IAgentTool BindTo(AgentWorkspace workspace) => this;

    Task<string> ExecuteAsync(string argumentsJson, CancellationToken ct);
}
