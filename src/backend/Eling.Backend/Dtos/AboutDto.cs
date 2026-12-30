using System.Text.Json.Serialization;
using Eling.Backend.Updates;

namespace Eling.Backend.Dtos;

/// <summary>
/// Version block carried by every <c>recall</c> response. The update fields are
/// serialized only when a newer release is available.
/// </summary>
public sealed class AboutDto
{
    [JsonPropertyName("currentVersion")]
    public string CurrentVersion { get; set; } = string.Empty;

    [JsonPropertyName("latestVersion")]
    public string? LatestVersion { get; set; }

    [JsonPropertyName("updateAvailable")]
    public bool UpdateAvailable { get; set; }

    [JsonPropertyName("releaseUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReleaseUrl { get; set; }

    [JsonPropertyName("installHint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InstallHint { get; set; }

    [JsonPropertyName("offerHint")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OfferHint { get; set; }

    /// <summary>Maps a status to the about block; the update fields are set only when a newer release exists.</summary>
    public static AboutDto FromStatus(UpdateStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        var latest = string.IsNullOrWhiteSpace(status.LatestVersion) ? null : status.LatestVersion;
        var about = new AboutDto
        {
            CurrentVersion = status.CurrentVersion,
            LatestVersion = latest,
            UpdateAvailable = status.UpdateAvailable && latest is not null,
        };

        if (about.UpdateAvailable)
        {
            about.ReleaseUrl = status.ReleaseUrl ?? string.Empty;
            about.InstallHint = InstallHintForCurrentPlatform();
            about.OfferHint = OfferHintText;
        }

        return about;
    }

    /// <summary>About block for when no update status is available; never reports an update.</summary>
    public static AboutDto Unavailable(string currentVersion)
        => new() { CurrentVersion = currentVersion ?? string.Empty };

    /// <summary>Instruction for the agent: offer the update unprompted, at most once per day per conversation.</summary>
    private const string OfferHintText =
        "A newer Eling release exists. Offer it without waiting to be asked, but never interrupt work: finish "
        + "the user's task first, then tell them the current and latest version and let them choose with the host's "
        + "question tool (plain text if none), in their language: 'Update now (Recommended)', 'Show release notes' "
        + "(releaseUrl), or 'Later'. On 'Later', call self_update with later=true, which silences the offer for the "
        + "rest of the day. Offer it at most once per day in a conversation. Run installHint only for 'Update now'.";

    /// <summary>One-line installer for the current OS, from <c>INSTALL.md</c>.</summary>
    public static string InstallHintForCurrentPlatform()
        => OperatingSystem.IsWindows()
            ? "irm https://raw.githubusercontent.com/azhe403/eling-agent/main/scripts/install.ps1 | iex"
            : "curl -fsSL https://raw.githubusercontent.com/azhe403/eling-agent/main/scripts/install.sh | bash";
}
