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
    bool IsDefault = false,
    Dictionary<string, long>? ContextSizes = null,
    Dictionary<string, long>? ManualContextSizes = null,
    Dictionary<string, long>? EstimatedContextSizes = null,
    List<string>? HiddenModels = null,
    Dictionary<string, string>? ModelLabels = null);

/// <summary>The fields of a provider form. Null is left out of the request, which keeps the stored value.</summary>
public sealed record ChatProviderChange(
    string? Name = null,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null,
    Dictionary<string, long>? ManualContextSizes = null,
    List<string>? HiddenModels = null)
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

/// <summary>
/// The provider and model one chat uses. <c>UsedClaudeCode</c> means that Claude Code keeps its
/// own copy of messages of the chat. <c>ContextTokens</c> is how full the context is.
/// </summary>
public sealed record ChatSelectionDto(
    string? ProviderId,
    string? Model,
    string? Kind = null,
    bool Missing = false,
    bool UsedClaudeCode = false,
    long? ContextTokens = null);

/// <summary><c>ContextSizes</c> has the size in tokens of each model for which it is known, <c>EstimatedContextSizes</c> a likely size of others, <c>ModelLabels</c> the version a short name stands for.</summary>
public sealed record ModelListDto(
    List<string> Models,
    Dictionary<string, long>? ContextSizes = null,
    Dictionary<string, long>? EstimatedContextSizes = null,
    Dictionary<string, string>? ModelLabels = null);

public sealed record ProviderTestResultDto(
    bool Ok,
    string Message);
