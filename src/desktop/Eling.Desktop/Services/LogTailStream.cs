using System;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// The live log tail (GET /api/logs/tail, SSE). Each frame is
/// <c>{"line":"..."}</c>; this unwraps it into plain lines and leaves the
/// filtering to its consumer.
/// </summary>
public sealed class LogTailStream : IDisposable
{
    private readonly SseStream _stream;
    private readonly ILogger _logger;

    public event Action<string>? LineReceived;
    public event Action<string>? StatusChanged;

    public LogTailStream(
        string baseUrl,
        string path,
        ILogger<LogTailStream> logger,
        Func<HttpClient>? httpClientFactory = null)
    {
        _logger = logger;
        _stream = new SseStream(baseUrl, path, logger, httpClientFactory);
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
            using var document = JsonDocument.Parse(data);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("line", out var line)
                && line.ValueKind == JsonValueKind.String)
            {
                LineReceived?.Invoke(line.GetString()!);
            }
        }
        catch (JsonException ex)
        {
            // One malformed frame must not tear down the live stream, but a
            // silent drop would make a broken backend look like a quiet one.
            _logger.LogWarning(ex, "Dropped a malformed log tail frame");
        }
    }

    public void Start() => _stream.Start();

    public void Stop() => _stream.Stop();

    public void Dispose() => _stream.Dispose();
}
