using System;

namespace Eling.Desktop.Models;

/// <summary>One registered Eling backend the desktop can connect to.</summary>
public sealed record ElingInstance(
    string Id,
    string Name,
    string? Url)
{
    public bool IsLocal => string.IsNullOrWhiteSpace(Url);

    /// <summary>By its address. A loopback address can still be a tunnel to another computer.</summary>
    public bool IsOnThisComputer => IsLocal || (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.IsLoopback);
}
