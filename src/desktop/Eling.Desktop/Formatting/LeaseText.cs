using System;
using System.Linq;

namespace Eling.Desktop.Formatting;

/// <summary>The wording the lease rows share.</summary>
public static class LeaseText
{
    /// <summary>A duration in its two largest units, such as "4m 10s".</summary>
    public static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, Math.Floor(seconds)));
        if (span.TotalMinutes < 1) return $"{span.Seconds}s";
        if (span.TotalHours < 1) return $"{span.Minutes}m {span.Seconds}s";
        return span.TotalDays < 1 ? $"{span.Hours}h {span.Minutes}m" : $"{(int)span.TotalDays}d {span.Hours}h";
    }

    public static string Moment(DateTimeOffset at) => at.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>The last folder of a path from any OS: the backend may run on another one.</summary>
    public static string WorkspaceName(string root) =>
        root.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? root;
}
