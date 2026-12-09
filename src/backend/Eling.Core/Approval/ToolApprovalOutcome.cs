namespace Eling.Core.Approval;

/// <summary>
/// The gate's answer to one tool call: whether it may run, whether a standing
/// grant covered it rather than a person clicking, whether nobody answered in
/// time, and a message the tool passes on to the agent.
///
/// <para>
/// <see cref="Expired"/> is the "nobody answered" case, distinct from a
/// denial. The trailing fields default to a manual, unexpired approval with
/// nothing to explain, so the common "yes" is <c>new ToolApprovalOutcome(true)</c>.
/// </para>
/// </summary>
public sealed record ToolApprovalOutcome(
    bool Approved,
    bool Auto = false,
    bool Expired = false,
    string Message = "");
