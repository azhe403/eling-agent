using System;
using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>
/// System notifications for attention entries: the channel that leaves the
/// window. The in-app toast stays; this one only fires when the person opted
/// in and the window is minimized or unfocused. Implementations never throw:
/// they log a failure and return the reason.
/// </summary>
public interface INativeToastService
{
    /// <summary>Whether a notification can be shown here, as far as is known.</summary>
    bool IsSupported { get; }

    /// <summary>The user clicked a notification. Raised on any thread, and not by every system.</summary>
    event Action? Clicked;

    /// <summary>Finds out whether notifications work here. Does not block the caller.</summary>
    Task CheckAsync();

    /// <summary>Shows one notification. Returns null when it was handed to the system, or the reason it was not.</summary>
    Task<string?> ShowAsync(string title, string message);
}
