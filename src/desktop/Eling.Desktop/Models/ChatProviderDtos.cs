namespace Eling.Desktop.Models;

/// <summary>One chat provider as the backend stores it. The API key itself never comes back.</summary>
public sealed record ChatProviderDto(
    string Id,
    string Name,
    string Kind,
    bool Enabled,
    string? BaseUrl = null,
    string? Model = null,
    bool HasKey = false,
    string? ProgramPath = null,
    List<string>? ModelsCached = null,
    bool IsDefault = false);

/// <summary>The fields of a provider form. Null is left out of the request, which keeps the stored value.</summary>
public sealed record ChatProviderChange(
    string? Name = null,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null)
{
    /// <summary>Records print every member, and this one can carry the key.</summary>
    public override string ToString() => nameof(ChatProviderChange);
}

public sealed record ChatProviderStatusDto(
    string State,
    string? Message = null,
    string? Version = null,
    string? Path = null);

/// <summary>The installation of Claude Code on the machine of the backend: idle, running, succeeded or failed.</summary>
public sealed record ClaudeInstallDto(
    string State,
    string? Message = null,
    string? Output = null);

public sealed record ChatProviderSettingsDto(bool ClaudeCodeEnabled);

/// <summary>
/// The provider and model one chat uses. <c>UsedClaudeCode</c> means that Claude Code keeps its
/// own copy of messages of the chat.
/// </summary>
public sealed record ChatSelectionDto(
    string? ProviderId,
    string? Model,
    string? Kind = null,
    bool Missing = false,
    bool UsedClaudeCode = false);

public sealed record ModelListDto(List<string> Models);

public sealed record ProviderTestResultDto(
    bool Ok,
    string Message);
