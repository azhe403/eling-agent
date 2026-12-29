using Eling.Backend.Agent.Services;

namespace Eling.Backend.Agent.Ports;

/// <summary>
/// What the user has to allow before one call runs. <paramref name="Reason"/> is the sentence next
/// to the question; <paramref name="SessionGrantKey"/> is what "allow for this session" covers;
/// <paramref name="Command"/> is the command line that saved patterns are matched against.
/// </summary>
public sealed record ToolApproval(
    string Reason,
    string SessionGrantKey,
    CommandRequest? Command = null)
{
    /// <summary>For a call that runs without asking.</summary>
    public static ValueTask<ToolApproval?> NotNeeded => new((ToolApproval?)null);
}
