namespace Eling.Backend.Agent.Services.Claude;

/// <summary>The states of an installation in the API.</summary>
public static class ClaudeInstallState
{
    public const string Idle = "idle";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
}
