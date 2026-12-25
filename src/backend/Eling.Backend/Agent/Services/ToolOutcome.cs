using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>How a tool call ended, as stored with the chat and sent to clients.</summary>
public static class ToolOutcome
{
    public const string Ok = "ok";
    public const string Error = "error";
    public const string Denied = "denied";
    public const string Stopped = "stopped";

    /// <summary>
    /// The outcome of a stored message; null when it is not a tool result. Messages stored before the
    /// outcome existed only tell success from failure, never a denial or a stop.
    /// </summary>
    public static string? Of(AgentMessage message)
    {
        if (message.Role != AgentRole.Tool)
        {
            return null;
        }

        if (message.Outcome is Ok or Error or Denied or Stopped)
        {
            return message.Outcome;
        }

        var text = message.Text ?? string.Empty;
        return message.IsError || text.StartsWith("error:", StringComparison.Ordinal) || AgentToolJson.IsErrorEnvelope(text)
            ? Error
            : Ok;
    }
}
