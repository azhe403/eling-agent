namespace Eling.Backend.Agent.Ports;

/// <summary>Where a request goes. A class and not a record, because the text of a record would show the key.</summary>
public sealed class ProviderEndpoint(string baseUrl, string? apiKey)
{
    public string BaseUrl { get; } = baseUrl;

    public string? ApiKey { get; } = apiKey;
}
