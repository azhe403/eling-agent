using System.Text.Json.Serialization;
using Eling.Backend.Updates;

namespace Eling.Backend.Dtos;

/// <summary>The last self-update outcome as the dashboard reads it.</summary>
public sealed class LastUpdateDto
{
    [JsonPropertyName("fromVersion")]
    public string FromVersion { get; set; } = string.Empty;

    [JsonPropertyName("toVersion")]
    public string ToVersion { get; set; } = string.Empty;

    [JsonPropertyName("installedVersion")]
    public string InstalledVersion { get; set; } = string.Empty;

    [JsonPropertyName("appliedAt")]
    public DateTimeOffset AppliedAt { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>Maps the persisted marker, or <c>null</c> when it is unknown.</summary>
    public static LastUpdateDto? FromRecord(LastUpdateRecord? record)
        => record is null
            ? null
            : new LastUpdateDto
            {
                FromVersion = record.FromVersion,
                ToVersion = record.ToVersion,
                InstalledVersion = record.InstalledVersion,
                AppliedAt = record.AppliedAt,
                Status = record.Status,
            };
}
