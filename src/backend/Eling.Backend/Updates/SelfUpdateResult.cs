namespace Eling.Backend.Updates;

/// <summary>
/// Result of describing or applying an update, mirroring the documented tool
/// result shape: running version, on-disk version, newest release, and an
/// honest message about what still has to happen.
/// </summary>
public sealed record SelfUpdateResult
{
    public string Status { get; init; } = SelfUpdateStatus.UpToDate;

    public string CurrentVersion { get; init; } = string.Empty;

    public string InstalledVersion { get; init; } = string.Empty;

    public string? LatestVersion { get; init; }

    public bool UpdateAvailable { get; init; }

    public bool RestartRequired { get; init; }

    public string? ReleaseUrl { get; init; }

    public string? AssetName { get; init; }

    public string InstallDirectory { get; init; } = string.Empty;

    public DateTimeOffset? AppliedAt { get; init; }

    public string Message { get; init; } = string.Empty;

    public string? NextStep { get; init; }
}
