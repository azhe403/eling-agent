using System;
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
    public event Action<string>? OnStatusChanged;

    public SseClient(string baseUrl, ILogger<SseClient> logger)
    {
        _stream = new SseStream(baseUrl, "api/events/memories", logger);
        _stream.DataReceived += HandleData;
        _stream.StatusChanged += status => OnStatusChanged?.Invoke(status);
    }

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
        else if (!string.IsNullOrEmpty(data) && data != "connected")
        {
            OnMemoryChanged?.Invoke();
        }
    }

    public void Start() => _stream.Start();

    public void Stop() => _stream.Stop();

    public void Dispose() => _stream.Dispose();
}
