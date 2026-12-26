using System.Text.Json.Serialization;

namespace Eling.Backend.Agent.Services;

/// <summary>What runs the turns of a provider: an OpenAI-compatible API or the installed Claude Code program.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<LlmProviderKind>))]
public enum LlmProviderKind
{
    [JsonStringEnumMemberName(ProviderKindWire.Api)]
    Api,

    [JsonStringEnumMemberName(ProviderKindWire.ClaudeCode)]
    ClaudeCode
}
