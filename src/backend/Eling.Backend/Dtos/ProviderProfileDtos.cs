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
    bool IsDefault);

public record CreateProviderProfileRequest(
    string? Name,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null);

/// <summary>Null keeps a value. Also the body of a test, where the values are used without being saved.</summary>
public record UpdateProviderProfileRequest(
    string? Name = null,
    string? Kind = null,
    string? BaseUrl = null,
    string? Model = null,
    string? ApiKey = null,
    string? ProgramPath = null,
    bool? Enabled = null);

public record ProviderOrderRequest(List<string>? Ids);

public record ProviderStatusView(
    string State,
    string Message,
    string? Version = null,
    string? Path = null);

public record ProviderSettingsView(bool ClaudeCodeEnabled);

public record UpdateProviderSettingsRequest(bool? ClaudeCodeEnabled);

public record ClaudeInstallView(
    string State,
    string Message,
    string Output);
