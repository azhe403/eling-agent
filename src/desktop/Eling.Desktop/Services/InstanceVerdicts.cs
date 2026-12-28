namespace Eling.Desktop.Services;

/// <summary>The one sentence a probe result shows the user.</summary>
public static class InstanceVerdicts
{
    public static string Describe(InstanceStatus status) => status switch
    {
        InstanceStatus.Online => "Online.",
        InstanceStatus.AccessRefused => AccessRefusedException.UserMessage,
        InstanceStatus.AccessRequired => AccessRequiredException.UserMessage,
        _ => "Offline. Check that Eling runs there and the address is right.",
    };
}
