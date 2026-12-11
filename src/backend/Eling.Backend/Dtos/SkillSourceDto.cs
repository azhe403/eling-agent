using System.Text.Json.Serialization;
using Eling.Core.Skill;

namespace Eling.Backend.Dtos;

/// <summary>
/// Provenance of a sourced-external skill: which local agentic folder it came
/// from (<c>upstream</c> = the source key, or <c>store:&lt;repoKey&gt;</c>).
/// Absent (null) for the Eling catalog rows.
/// </summary>
public sealed class SkillSourceDto
{
    [JsonPropertyName("upstream")]
    public string Upstream { get; set; } = "";

    [JsonPropertyName("tracked")]
    public bool Tracked { get; set; }

    public static SkillSourceDto? From(SkillSource? source) =>
        source is null || string.IsNullOrEmpty(source.Upstream)
            ? null
            : new SkillSourceDto { Upstream = source.Upstream, Tracked = source.Tracked };
}
