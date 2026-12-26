namespace Eling.Backend.Dtos;

public record ProviderView(
    string? BaseUrl,
    string? Model,
    bool HasKey,
    List<string> ModelsCached);

public record UpdateProviderRequest(
    string? BaseUrl,
    string? Model,
    string? ApiKey);

/// <summary>
/// <paramref name="ContextSizes"/> has the size in tokens of each model for which it is known,
/// <paramref name="EstimatedContextSizes"/> a likely size of others,
/// and <paramref name="ModelLabels"/> the version a short name stands for.
/// </summary>
public record ModelListResponse(
    List<string> Models,
    IReadOnlyDictionary<string, long>? ContextSizes = null,
    IReadOnlyDictionary<string, long>? EstimatedContextSizes = null,
    IReadOnlyDictionary<string, string>? ModelLabels = null);

public record ProviderTestResponse(
    bool Ok,
    string Message);
