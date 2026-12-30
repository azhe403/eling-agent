using System.Text.Json.Serialization;

namespace Eling.Backend.Updates;

/// <summary>Persisted "Later" choice: the local calendar day, <c>yyyy-MM-dd</c>, on which the offer was silenced.</summary>
public sealed record UpdateSnoozeRecord
{
    [JsonPropertyName("local_date")]
    public string LocalDate { get; init; } = string.Empty;
}
