using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Formatting;

/// <summary>The words of the Docs page, as the dashboard writes them.</summary>
public static partial class DocText
{
    /// <summary>Status codes are shared, so the same number means something else for each kind.</summary>
    public static string Status(string kind, int status)
    {
        string[] names = kind.ToUpperInvariant() switch
        {
            "SPEC" => ["Proposed", "Approved", "Rejected", "Superseded"],
            "PLAN" => ["Draft", "Active", "Completed", "Superseded"],
            _ => ["Active", "Archived", "Superseded"]
        };
        return status >= 0 && status < names.Length ? names[status] : $"Status {status}";
    }

    public static string ReferenceKind(string kind) => kind == "AnchorLink" ? "Anchor Link" : kind;

    /// <summary>How long ago, or nothing when the time cannot be read.</summary>
    public static string Ago(string? time, DateTimeOffset now)
    {
        if (!DateTimeOffset.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var then)) return "";
        var age = now - then;
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes}m ago";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours}h ago";
        return age.TotalDays < 30 ? $"{(int)age.TotalDays}d ago" : then.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>Front matter is not text to read: the preview leaves it out, the source shows it.</summary>
    public static string WithoutFrontMatter(string content) => FrontMatter().Replace(content, "", 1);

    [GeneratedRegex(@"\A---[^\S\r\n]*\r?\n(?:[\s\S]*?\r?\n)?---[^\S\r\n]*(?:\r?\n|\z)")]
    private static partial Regex FrontMatter();
}
