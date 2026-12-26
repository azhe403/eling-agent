namespace Eling.Backend.Agent.Ports;

/// <summary>Starts the user's Claude Code program for a short question and returns what it answered.</summary>
public interface IClaudeCodeProcess
{
    /// <exception cref="TimeoutException">The program did not finish in time and was stopped.</exception>
    Task<ClaudeCodeOutput> RunAsync(string programPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct);
}
