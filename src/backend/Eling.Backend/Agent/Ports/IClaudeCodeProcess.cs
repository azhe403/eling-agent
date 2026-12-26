namespace Eling.Backend.Agent.Ports;

/// <summary>Starts the user's Claude Code program for a short question and returns what it answered.</summary>
public interface IClaudeCodeProcess
{
    /// <exception cref="TimeoutException">The program did not finish in time and was stopped.</exception>
    Task<ClaudeCodeOutput> RunAsync(string programPath, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct);

    /// <summary>Asks one question after another in the same run, and closes the input after the last answer.</summary>
    /// <exception cref="TimeoutException">The program did not finish in time and was stopped.</exception>
    Task<ClaudeCodeOutput> AskAsync(
        string programPath,
        IReadOnlyList<string> arguments,
        IReadOnlyList<ClaudeCodeQuestion> questions,
        TimeSpan timeout,
        CancellationToken ct);
}
