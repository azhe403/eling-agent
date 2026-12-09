namespace Eling.Core.Approval;

/// <summary>
/// The machine-wide wait limit: how long a tool call waits for a person
/// before its request expires. Read at the start of each call, so a change in
/// the dashboard applies to the next one.
/// </summary>
public sealed record ToolApprovalSettings(int WaitSeconds)
{
    /// <summary>The wait when nothing has been chosen: 50 seconds.</summary>
    public const int Default = 50;

    /// <summary>The shortest wait a person may choose.</summary>
    public const int Min = 10;

    /// <summary>The longest wait a person may choose.</summary>
    public const int Max = 300;

    /// <summary>
    /// Validates a chosen wait. On refusal <paramref name="settings"/> falls
    /// back to the default and <paramref name="refusal"/> says why, so a caller
    /// never ends up with an out-of-range value.
    /// </summary>
    public static bool TryCreate(int waitSeconds, out ToolApprovalSettings settings, out string? refusal)
    {
        if (waitSeconds < Min || waitSeconds > Max)
        {
            settings = new ToolApprovalSettings(Default);
            refusal = $"waitSeconds must be within {Min}-{Max}.";
            return false;
        }

        settings = new ToolApprovalSettings(waitSeconds);
        refusal = null;
        return true;
    }
}
