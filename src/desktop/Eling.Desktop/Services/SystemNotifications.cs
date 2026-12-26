using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>Chooses how this system shows notifications, and prepares their text.</summary>
public static class SystemNotifications
{
    public const int MaxTitle = 100;
    public const int MaxMessage = 400;

    public static OSPlatform CurrentPlatform =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? OSPlatform.Linux
        : RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ? OSPlatform.OSX
        : OSPlatform.Windows;

    public static INativeToastService Create(OSPlatform platform, ILoggerFactory loggers) =>
        platform == OSPlatform.Linux ? new LinuxNotificationService(
            new SessionNotificationBus(loggers.CreateLogger<SessionNotificationBus>()),
            loggers.CreateLogger<LinuxNotificationService>())
        : platform == OSPlatform.OSX ? new MacNotificationService(loggers.CreateLogger<MacNotificationService>())
        : new WindowsBalloonToastService(loggers.CreateLogger<WindowsBalloonToastService>());

    /// <summary>The text comes from the backend: without control characters and broken characters, and cut to a length.</summary>
    public static string Clean(string? text, int maxLength)
    {
        var clean = new StringBuilder();
        foreach (var rune in (text ?? "").EnumerateRunes())
        {
            if (rune.Value != '\n' && Rune.IsControl(rune)) clean.Append(' ');
            else clean.Append(rune);
        }

        var trimmed = clean.ToString().Trim();
        if (trimmed.Length <= maxLength) return trimmed;
        // Whole characters as the user sees them, so an emoji is not cut in two.
        var ends = StringInfo.ParseCombiningCharacters(trimmed);
        return trimmed[..ends.Last(end => end < maxLength)].TrimEnd() + "…";
    }
}
