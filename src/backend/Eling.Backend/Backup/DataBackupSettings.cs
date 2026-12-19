namespace Eling.Backend.Backup;

/// <summary>
/// The persisted backup configuration. <see cref="Token"/> is a secret: it is
/// written to the user-scope config file only, never returned by the API and
/// never part of a backup snapshot.
/// </summary>
public sealed record DataBackupSettings(
    string RemoteUrl,
    string Token,
    bool Enabled,
    int DebounceSeconds)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(RemoteUrl);
}

/// <summary>
/// The API view of the settings: the token is reduced to whether one exists
/// (and whether the environment supplies it instead of the stored value).
/// </summary>
public sealed record DataBackupSettingsView(
    string RemoteUrl,
    bool HasToken,
    bool TokenFromEnvironment,
    bool Enabled,
    int DebounceSeconds,
    string MirrorDirectory,
    bool IsConfigured);
