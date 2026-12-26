namespace Eling.Backend.Agent.Ports;

public interface IProviderClient
{
    Task<IReadOnlyList<ProviderModel>> ListModelsAsync(string baseUrl, string? apiKey, CancellationToken ct);
    Task<ProviderProbe> TestConnectionAsync(string baseUrl, string? apiKey, string? model, CancellationToken ct);
}
