using System;
using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Models;

/// <summary>The last few health round trips of one instance, and how they read on screen.</summary>
public sealed class PingHistory
{
    private const int Capacity = 5;
    private const int SlowMs = 300;
    private const int VerySlowMs = 1000;

    private readonly Queue<int> _samples = new();
    private int? _last;
    private DateTime _checkedAt;

    public void Add(int milliseconds, DateTime checkedAt)
    {
        _last = milliseconds;
        _checkedAt = checkedAt;
        _samples.Enqueue(milliseconds);
        while (_samples.Count > Capacity)
        {
            _samples.Dequeue();
        }
    }

    public void Clear()
    {
        _last = null;
        _samples.Clear();
    }

    /// <summary>"184 ms", or empty when the instance has not answered.</summary>
    public string Text => _last is { } ms ? Format(ms) : "";

    /// <summary>Grey normally, amber above 300 ms, red above 1 s.</summary>
    public string Color => _last switch
    {
        > VerySlowMs => "#ef4444",
        > SlowMs => "#f59e0b",
        _ => "#9ca3af",
    };

    /// <summary>The tooltip line, or empty when the instance has not answered.</summary>
    public string Summary => _last is { } ms
        ? $"Ping {Format(ms)} (average {Format((int)Math.Round(_samples.Average()))} over {_samples.Count}), checked {_checkedAt:HH:mm:ss}"
        : "";

    private static string Format(int milliseconds) => milliseconds < 1 ? "<1 ms" : $"{milliseconds} ms";
}
