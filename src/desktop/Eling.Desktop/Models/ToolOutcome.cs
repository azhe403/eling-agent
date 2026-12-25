using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>How the backend says a tool call ended.</summary>
public static class ToolOutcome
{
    public const string Ok = "ok";
    public const string Error = "error";
    public const string Denied = "denied";
    public const string Stopped = "stopped";

    /// <summary>Backends that predate the outcome only tell success from failure.</summary>
    public static string Resolve(string? outcome, bool? isError, string output) => outcome switch
    {
        Ok or Error or Denied or Stopped => outcome,
        _ => isError == true || ToolOutputFormatter.IsError(output) ? Error : Ok
    };
}
