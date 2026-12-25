using Eling.Backend.Agent.Ports;

namespace Eling.Backend.Agent.Services;

/// <summary>The names used for approval modes and decisions in the chat API.</summary>
public static class ApprovalWire
{
    /// <summary>Anything but "auto" asks, so a missing or misspelled mode never runs tools unattended.</summary>
    public static ApprovalMode ParseMode(string? mode) =>
        string.Equals(mode, "auto", StringComparison.OrdinalIgnoreCase) ? ApprovalMode.Auto : ApprovalMode.Ask;

    public static ApprovalDecision? ParseDecision(string? decision) => decision switch
    {
        "allow" => ApprovalDecision.Allow,
        "allow_session" => ApprovalDecision.AllowSession,
        "deny" => ApprovalDecision.Deny,
        _ => null
    };

    public static string Format(ApprovalDecision decision) => decision switch
    {
        ApprovalDecision.Allow => "allow",
        ApprovalDecision.AllowSession => "allow_session",
        _ => "deny"
    };
}
