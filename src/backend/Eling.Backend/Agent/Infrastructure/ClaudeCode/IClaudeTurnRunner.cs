namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>Runs Claude Code for one turn.</summary>
public interface IClaudeTurnRunner
{
    /// <summary>Returns when the program and everything it started have ended, also after a cancellation.</summary>
    /// <param name="start">What to run.</param>
    /// <param name="onLine">Receives each line of output, and returns true for the last one of the run.</param>
    /// <param name="ct">Stops the program.</param>
    Task<ClaudeTurnExit> RunAsync(ClaudeTurnStart start, Func<string, Task<bool>> onLine, CancellationToken ct);
}
