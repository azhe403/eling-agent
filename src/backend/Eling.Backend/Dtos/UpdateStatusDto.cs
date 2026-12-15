using System.Text.Json.Serialization;
using Eling.Backend.Updates;

namespace Eling.Backend.Dtos;

/// <summary>
/// Full update status for <c>GET api/update/status</c>: the cached release
/// check, what is on disk, the last applied update, and the live install state.
/// </summary>
public sealed class UpdateStatusDto
{
    [JsonPropertyName("currentVersion")]
    public string CurrentVersion { get; set; } = string.Empty;

    [JsonPropertyName("latestVersion")]
    public string? LatestVersion { get; set; }

    [JsonPropertyName("updateAvailable")]
    public bool UpdateAvailable { get; set; }

    [JsonPropertyName("releaseUrl")]
    public string? ReleaseUrl { get; set; }

    [JsonPropertyName("releaseNotes")]
    public string? ReleaseNotes { get; set; }

    [JsonPropertyName("checkedAt")]
    public DateTimeOffset CheckedAt { get; set; }

    [JsonPropertyName("channel")]
    public string Channel { get; set; } = string.Empty;

    /// <summary>Version of the binary on disk (differs from current after a swap).</summary>
    [JsonPropertyName("installedVersion")]
    public string? InstalledVersion { get; set; }

    /// <summary>Whether the on-disk binary is newer than the running process.</summary>
    [JsonPropertyName("restartRequired")]
    public bool RestartRequired { get; set; }

    /// <summary>Whether this instance is an installed release that can be updated.</summary>
    [JsonPropertyName("installSupported")]
    public bool InstallSupported { get; set; }

    /// <summary>Last recorded self-update outcome, when any.</summary>
    [JsonPropertyName("lastUpdate")]
    public LastUpdateDto? LastUpdate { get; set; }

    /// <summary>Live install state, polled by the dashboard while it runs.</summary>
    [JsonPropertyName("install")]
    public SelfUpdateRunState? Install { get; set; }

    /// <summary>Maps a checker status to its wire shape.</summary>
    public static UpdateStatusDto FromStatus(UpdateStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        return new UpdateStatusDto
        {
            CurrentVersion = status.CurrentVersion,
            LatestVersion = status.LatestVersion,
            UpdateAvailable = status.UpdateAvailable,
            ReleaseUrl = status.ReleaseUrl,
            ReleaseNotes = status.ReleaseNotes,
            CheckedAt = status.CheckedAt,
            Channel = status.Channel,
        };
    }
}
