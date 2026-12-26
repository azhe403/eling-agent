using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Infrastructure.Ai;

/// <summary>
/// Estimates context sizes from the public list of models.dev, for providers that do not report them.
/// The whole list is downloaded and searched here, so no model name leaves this machine.
/// </summary>
public sealed class ModelSizeCatalog(
    IHttpClientFactory httpFactory,
    string dataDir,
    ILogger<ModelSizeCatalog> logger,
    TimeProvider? timeProvider = null) : IDisposable
{
    public const string DisableVariable = "ELING_DISABLE_MODEL_CATALOG";

    private const string ListUrl = "https://models.dev/api.json";
    private const string FileName = "model-context-sizes.json";
    private const long MaxListBytes = 64 * 1024 * 1024;

    /// <summary>The share of the listed offers of a model that has to be close to its most common size.</summary>
    private const double NeededAgreement = 0.8;
    private const double CloseBy = 0.1;

    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(7);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(20);

    private readonly string _filePath = Path.Combine(dataDir, FileName);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot? _snapshot;
    private DateTimeOffset _nextTry = DateTimeOffset.MinValue;

    /// <summary>The likely sizes of the models that are listed clearly. Empty when nothing can be said; never fails.</summary>
    /// <param name="baseUrl">The address of the provider. A local server sets its own limits, so it gets no estimate.</param>
    /// <param name="models">The names the provider uses.</param>
    public async Task<IReadOnlyDictionary<string, long>> EstimateAsync(string? baseUrl, IReadOnlyList<string> models, CancellationToken ct)
    {
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        if (models.Count == 0 || IsDisabled() || IsLocal(baseUrl))
        {
            return found;
        }

        var sizes = await GetSizesAsync(ct);
        foreach (var model in models)
        {
            if (sizes.TryGetValue(Normalize(model), out var size))
            {
                found[model] = size;
            }
        }

        return found;
    }

    public void Dispose() => _gate.Dispose();

    private static bool IsDisabled() =>
        Environment.GetEnvironmentVariable(DisableVariable) is { } value
        && (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static bool IsLocal(string? baseUrl)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.IsLoopback)
        {
            return true;
        }

        if (!IPAddress.TryParse(uri.IdnHost, out var address))
        {
            return !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6UniqueLocal || address.IsIPv6LinkLocal;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 || (bytes[0] == 172 && bytes[1] is >= 16 and < 32) || (bytes[0] == 192 && bytes[1] == 168);
    }

    private async Task<IReadOnlyDictionary<string, long>> GetSizesAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            _snapshot ??= ReadFile();
            var now = _timeProvider.GetUtcNow();
            if ((_snapshot is null || now - _snapshot.FetchedAt > MaxAge) && now >= _nextTry)
            {
                _nextTry = now + RetryDelay;
                if (await DownloadAsync(ct) is { Count: > 0 } sizes)
                {
                    _snapshot = new Snapshot(now, sizes);
                    WriteFile(_snapshot);
                }
            }

            return _snapshot?.Sizes ?? [];
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, long>?> DownloadAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(DownloadTimeout);
            using var http = httpFactory.CreateClient(nameof(ModelSizeCatalog));
            http.MaxResponseContentBufferSize = MaxListBytes;
            var body = await http.GetByteArrayAsync(ListUrl, timeout.Token);
            using var document = JsonDocument.Parse(body);
            var sizes = Summarize(document.RootElement);
            logger.LogInformation("The public list of model sizes was loaded ({Count} models)", sizes.Count);
            return sizes;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "The public list of model sizes could not be loaded; sizes stay unknown or as they were");
            return null;
        }
    }

    /// <summary>Keeps a model only when the providers that offer it largely agree on its size.</summary>
    private static Dictionary<string, long> Summarize(JsonElement providers)
    {
        var offers = new Dictionary<string, List<long>>(StringComparer.Ordinal);
        foreach (var provider in Properties(providers))
        {
            if (provider.Value.ValueKind != JsonValueKind.Object || !provider.Value.TryGetProperty("models", out var models))
            {
                continue;
            }

            foreach (var model in Properties(models))
            {
                if (ReadSize(model.Value) is not { } size)
                {
                    continue;
                }

                var name = Normalize(model.Name);
                if (!offers.TryGetValue(name, out var known))
                {
                    offers[name] = known = [];
                }

                known.Add(size);
            }
        }

        var agreed = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var offer in offers)
        {
            var common = offer.Value.GroupBy(size => size).OrderByDescending(group => group.Count()).ThenBy(group => group.Key).First().Key;
            if (offer.Value.Count(size => Math.Abs(size - common) <= common * CloseBy) >= offer.Value.Count * NeededAgreement)
            {
                agreed[offer.Key] = common;
            }
        }

        return agreed;
    }

    private static IEnumerable<JsonProperty> Properties(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object ? element.EnumerateObject() : [];

    private static long? ReadSize(JsonElement model) =>
        model.ValueKind == JsonValueKind.Object
        && model.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Object
        && limit.TryGetProperty("context", out var context) && context.ValueKind == JsonValueKind.Number
        && context.TryGetInt64(out var size) && size > 0
            ? size
            : null;

    /// <summary>Without the vendor, and with one way to write separators: "Vendor/Model-5.5" is "model-5-5".</summary>
    private static string Normalize(string model)
    {
        var name = new StringBuilder(model.Length);
        foreach (var letter in model[(model.LastIndexOf('/') + 1)..])
        {
            name.Append(char.IsLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : '-');
        }

        return name.ToString();
    }

    private Snapshot? ReadFile()
    {
        try
        {
            var snapshot = File.Exists(_filePath)
                ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_filePath), JsonDefaults.Shared)
                : null;
            return snapshot?.Sizes is null ? null : snapshot;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The saved model sizes {Path} cannot be read; they are loaded again", _filePath);
            return null;
        }
    }

    private void WriteFile(Snapshot snapshot)
    {
        var temp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, JsonDefaults.Shared));
            File.Move(temp, _filePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "The model sizes could not be saved to {Path}; they are loaded again after a restart", _filePath);
        }
    }

    private sealed record Snapshot(
        DateTimeOffset FetchedAt,
        Dictionary<string, long> Sizes);
}
