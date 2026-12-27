using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Eling.Desktop.Models;

/// <summary>
/// The shell configuration of one instance. Saving replaces all of it, so fields this app
/// does not know are kept in <see cref="Other"/> and sent back.
/// </summary>
public sealed record ShellConfigDto
{
    public bool Enabled { get; init; }
    public bool RestrictToAllowedDirectories { get; init; } = true;
    public List<ShellDirectoryRuleDto> AllowedDirectories { get; init; } = [];
    public List<ShellCommandRuleDto> BlockedCommands { get; init; } = [];
    public bool RootGuardrail { get; init; } = true;
    public int DefaultTimeoutSeconds { get; init; }
    public int MaxOutputBytes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; init; }
}

public sealed record ShellDirectoryRuleDto
{
    public string Path { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; init; }
}

public sealed record ShellCommandRuleDto
{
    public string Pattern { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public DateTimeOffset? CreatedAt { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; init; }
}
