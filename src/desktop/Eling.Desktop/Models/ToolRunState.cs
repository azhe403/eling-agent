namespace Eling.Desktop.Models;

/// <summary>Where one tool call stands in the transcript.</summary>
public enum ToolRunState
{
    Running,
    WaitingForApproval,
    Done,
    Failed,
    Denied,
    Stopped
}
