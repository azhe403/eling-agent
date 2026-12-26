namespace Eling.Backend.Agent.Ports;

/// <summary>The output can name the user's account, so it is read but never logged or passed on.</summary>
public sealed record ClaudeCodeOutput(
    int ExitCode,
    string StandardOutput)
{
    public override string ToString() => $"{nameof(ClaudeCodeOutput)} exit code {ExitCode}";
}
