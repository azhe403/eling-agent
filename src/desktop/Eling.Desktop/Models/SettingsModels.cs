using Eling.Desktop.Services;

namespace Eling.Desktop.Models;

public enum SettingsSection
{
    ChatProviders,
    Approvals,
    AllowPatterns,
    Instances,
    App,
    Logs,
    Backup,
    Updates
}

/// <summary>The instance whose settings are shown.</summary>
public sealed record SettingsInstance(
    string Id,
    ElingApiClient Api,
    bool IsOnThisComputer = false);
