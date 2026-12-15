using System.Text.Json.Serialization;

namespace Eling.Backend.Updates;

/// <summary>
/// What the last self-update did, as recorded in
/// <c>&lt;user-scope&gt;/config/last-update.json</c>. <c>installed_version</c> is
/// what is on disk, which is what the version gate and the update check compare
/// against; <c>status</c> distinguishes an applied swap from a staged one.
/// </summary>
public sealed record LastUpdateRecord
{
    [JsonPropertyName("from_version")]
    public string FromVersion { get; init; } = string.Empty;

    [JsonPropertyName("to_version")]
    public string ToVersion { get; init; } = string.Empty;

    [JsonPropertyName("installed_version")]
    public string InstalledVersion { get; init; } = string.Empty;

    [JsonPropertyName("applied_at")]
    public DateTimeOffset AppliedAt { get; init; }

    [JsonPropertyName("status")]
    public string Status { get; init; } = string.Empty;
}
