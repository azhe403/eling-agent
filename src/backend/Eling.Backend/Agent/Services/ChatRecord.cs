using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Agent.Services.Claude;
using Eling.Backend.Converters;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// A stored conversation as it is persisted: the row fields plus the flattened
/// message history, both of which the store round-trips through JSON.
/// </summary>
public sealed class ChatRecord
{
    public string Id { get; set; } = string.Empty;
    public string Workspace { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Context recalled for the system prompt on the first turn and reused by later ones.</summary>
    public string? RecalledContext { get; set; }

    /// <summary>The chosen provider; null uses the default one.</summary>
    [JsonConverter(typeof(StoredProviderIdJsonConverter))]
    public LlmProviderId? ProviderId { get; set; }

    /// <summary>Kept beside the id, because the profile it names can be removed.</summary>
    public LlmProviderKind? ProviderKind { get; set; }

    /// <summary>The chosen model; null uses the one of the provider.</summary>
    public string? Model { get; set; }

    /// <summary>The provider of the last turn, which can differ from the one chosen for the next.</summary>
    [JsonConverter(typeof(StoredProviderIdJsonConverter))]
    public LlmProviderId? LastProviderId { get; set; }

    /// <summary>How full the context was after the last answer; null when the provider did not say.</summary>
    public ChatContextUsage? ContextUsage { get; set; }

    /// <summary>The Claude Code session of this chat; null until Claude Code ran in it.</summary>
    public ClaudeSession? ClaudeSession { get; set; }

    public List<AgentMessage> Messages { get; set; } = [];

    /// <summary>The file this chat was last read from or saved to; null until then.</summary>
    [JsonIgnore]
    public string? StoredPath { get; set; }
}
