using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// The memories event stream as the shell knows it: the transport is
/// <see cref="SseStream"/> and this maps its topic payloads to the events the
/// shell subscribes to.
/// </summary>
public sealed class SseClient : IDisposable
{
    private readonly SseStream _stream;

    public event Action? OnMemoryChanged;
    public event Action? OnRuntimesChanged;
    public event Action? OnCodebaseChanged;
    public event Action? OnAuditChanged;
    public event Action<string>? OnStatusChanged;

    public SseClient(
        string baseUrl,
        ILogger<SseClient> logger,
        Func<HttpClient>? httpClientFactory = null)
    {
        _stream = new SseStream(baseUrl, "api/events/memories", logger, httpClientFactory);
        _stream.DataReceived += HandleData;
        _stream.StatusChanged += status => OnStatusChanged?.Invoke(status);
    }

    /// <summary>
    /// The topics that mean "memory data changed". The stream is shared, so a
    /// docs/skills/database/audit event is another page's business and must not
    /// reload this panel - the same filter the dashboard pages apply.
    /// </summary>
    private static readonly HashSet<string> MemoryTopics = new(StringComparer.Ordinal)
    {
        "dashboard",
        "coordinator"
    };

    private void HandleData(string data)
    {
        if (data == "runtimes")
        {
            OnRuntimesChanged?.Invoke();
        }
        else if (data == "codebase")
        {
            OnCodebaseChanged?.Invoke();
        }
        else if (data is "audit:changes" or "audit:access")
        {
            OnAuditChanged?.Invoke();
        }
        else if (MemoryTopics.Contains(data))
        {
            OnMemoryChanged?.Invoke();
        }
    }

    public void Start() => _stream.Start();

    public void Stop() => _stream.Stop();

    public void Dispose() => _stream.Dispose();
}
