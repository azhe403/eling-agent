using System;
using System.Text.Json;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// The codebase rebuild progress stream. Every frame is a whole job snapshot as
/// JSON, so each one replaces the previous state rather than patching it.
/// </summary>
public sealed class CodebaseRebuildStream : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SseStream _stream;
    private readonly ILogger _logger;

    public event Action<CodebaseRebuildProgressDto>? ProgressChanged;
    public event Action<string>? StatusChanged;

    public CodebaseRebuildStream(string baseUrl, ILogger<CodebaseRebuildStream> logger, Func<HttpClient>? httpClientFactory = null)
    {
        _logger = logger;
        _stream = new SseStream(baseUrl, "api/events/codebase-rebuild", logger, httpClientFactory);
        _stream.DataReceived += HandleData;
        _stream.StatusChanged += status => StatusChanged?.Invoke(status);
    }

    private void HandleData(string data)
    {
        if (string.IsNullOrWhiteSpace(data) || data == "connected")
        {
            return;
        }

        try
        {
            var progress = JsonSerializer.Deserialize<CodebaseRebuildProgressDto>(data, JsonOptions);
            if (progress is not null)
            {
                ProgressChanged?.Invoke(progress);
            }
        }
        catch (JsonException ex)
        {
            // A malformed frame must never tear down a live stream, but dropping
            // it silently would make a broken backend look identical to a quiet one.
            _logger.LogWarning(ex, "Dropped a malformed codebase rebuild frame");
        }
    }

    public void Start() => _stream.Start();

    public void Stop() => _stream.Stop();

    public void Dispose() => _stream.Dispose();
}
