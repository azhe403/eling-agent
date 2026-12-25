using System;
using System.Globalization;

namespace Eling.Desktop.Formatting;

/// <summary>Short durations for the transcript: "120 ms", "3.4 s", "2m 05s".</summary>
public static class DurationText
{
    public static string Format(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        if (duration.TotalSeconds < 1) return $"{(int)duration.TotalMilliseconds} ms";
        if (duration.TotalSeconds < 60) return duration.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
        return $"{(int)duration.TotalMinutes}m {duration.Seconds:00}s";
    }
}
