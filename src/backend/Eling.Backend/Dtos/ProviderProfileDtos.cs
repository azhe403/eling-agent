namespace Eling.Backend.Dtos;

public record ProviderProfileView(
    string Id,
    string Name,
    string Kind,
    bool Enabled,
    string? BaseUrl,
    string? Model,
    bool HasKey,
    string? ProgramPath,
    IReadOnlyList<string> ModelsCached,
    bool IsDefault,
    IReadOnlyDictionary<string, long>? ContextSizes = null,
    IReadOnlyDictionary<string, long>? ManualContextSizes = null,
    IReadOnlyDictionary<string, long>? EstimatedContextSizes = null,
    IReadOnlyList<string>? HiddenModels = null,
    IReadOnlyDictionary<string, string>? ModelLabels = null);

public record CreateProviderProfileRequest(
    string? Name,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null);

/// <summary>
/// Null keeps a value. Also the body of a test, where the values are used without being saved.
/// <c>ManualContextSizes</c> replaces all sizes entered before, and <c>HiddenModels</c> all models hidden before.
/// </summary>
public record UpdateProviderProfileRequest(
    string? Name = null,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null,
    Dictionary<string, long>? ManualContextSizes = null,
    List<string>? HiddenModels = null);

public record ProviderOrderRequest(List<string>? Ids);

public record ProviderStatusView(
    string State,
    string Message,
    string? Version = null,
    string? Path = null);

public record ClaudeInstallView(
    string State,
    string Message,
    string Output);
