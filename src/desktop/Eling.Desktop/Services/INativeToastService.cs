namespace Eling.Desktop.Services;

/// <summary>
/// OS-level toast for attention notifications: the channel that leaves the
/// window. The in-app toast stays; this one only fires when the person opted
/// in and the window is minimized or unfocused. Implementations are
/// best-effort and never throw - an unsupported platform just reports false.
/// </summary>
public interface INativeToastService
{
    /// <summary>Whether this OS can show a native toast at all.</summary>
    bool IsSupported { get; }

    /// <summary>Shows one toast; false when nothing was shown.</summary>
    bool Show(string title, string message);
}
