namespace Eling.Desktop.Services;

/// <summary>Reachability of one Eling instance.</summary>
public enum InstanceStatus
{
    Unknown,
    Online,
    Offline,
    AccessRefused,

    /// <summary>Behind Cloudflare Access with no service token stored.</summary>
    AccessRequired,
}
