using System;
using System.Text.Json;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// The notification feed stream. Every frame is a whole snapshot as JSON, so
/// each one replaces the previous state rather than patching it.
/// </summary>
public sealed class NotificationStream : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly SseStream _stream;
    private readonly ILogger _logger;

    public event Action<NotificationSnapshotDto>? SnapshotReceived;
    public event Action<string>? StatusChanged;

    public NotificationStream(string baseUrl, ILogger<NotificationStream> logger, Func<HttpClient>? httpClientFactory = null)
    {
        _logger = logger;
        _stream = new SseStream(baseUrl, "api/events/notifications", logger, httpClientFactory);
        _stream.DataReceived += HandleData;
        _stream.StatusChanged += status => StatusChanged?.Invoke(status);
    }

    private void HandleData(string data)
    {
        if (string.IsNullOrWhiteSpace(data) || data == "connected") return;
        try
        {
            var snapshot = JsonSerializer.Deserialize<NotificationSnapshotDto>(data, JsonOptions);
            if (snapshot is not null) SnapshotReceived?.Invoke(snapshot);
        }
        catch (JsonException ex)
        {
            // A malformed frame must never tear down a live stream.
            _logger.LogWarning(ex, "Malformed notification frame dropped");
        }
    }

    public void Start() => _stream.Start();

    public void Stop() => _stream.Stop();

    public void Dispose() => _stream.Dispose();
}
