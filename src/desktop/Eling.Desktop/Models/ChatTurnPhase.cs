namespace Eling.Desktop.Models;

/// <summary>What a running turn is busy with, as far as the status line is concerned.</summary>
public enum ChatTurnPhase
{
    Waiting,
    Thinking,
    Tool,
    Approval,
    Writing
}
