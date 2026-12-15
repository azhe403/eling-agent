using System;
using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Models;

/// <summary>
/// One log line as the viewer paints it: the raw text plus the level read from
/// it, which decides the colour. The matching helpers mirror the dashboard's
/// client-side filter so both viewers agree on what a level means.
/// </summary>
public sealed record LogLineRow(
    string Text,
    string Level)
{
    private static readonly Dictionary<string, string[]> LevelTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DEBUG"] = ["DEBUG", "DBG"],
        ["INFO"] = ["INFO", "INF"],
        ["WARN"] = ["WARN", "WRN"],
        ["ERROR"] = ["ERROR", "ERR"],
        ["FATAL"] = ["FATAL", "FTL", "CRT", "CRITICAL"],
    };

    // JSONL lines carry the full Serilog level name in a "Level" field, so the
    // bracket tokens above never match them.
    private static readonly Dictionary<string, string[]> JsonlLevels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["DEBUG"] = ["Debug"],
        ["INFO"] = ["Information"],
        ["WARN"] = ["Warning"],
        ["ERROR"] = ["Error"],
        ["FATAL"] = ["Fatal"],
    };

    public static LogLineRow From(string line) => new(line, LevelOf(line));

    /// <summary>A short level name for one raw line: info, warn, error or debug.</summary>
    public static string LevelOf(string line)
    {
        if (line.TrimStart().StartsWith('{'))
        {
            foreach (var (level, names) in JsonlLevels)
            {
                if (names.Any(name => line.Contains($"\"Level\":\"{name}\"", StringComparison.OrdinalIgnoreCase)))
                {
                    return Normalize(level);
                }
            }

            return "info";
        }

        foreach (var (level, tokens) in LevelTokens)
        {
            if (tokens.Any(token => line.Contains($"[{token}]", StringComparison.OrdinalIgnoreCase)))
            {
                return Normalize(level);
            }
        }

        return "info";
    }

    private static string Normalize(string level) => level.ToUpperInvariant() switch
    {
        "ERROR" or "FATAL" => "error",
        "WARN" => "warn",
        "DEBUG" => "debug",
        _ => "info",
    };

    /// <summary>The dashboard's level filter: "all" keeps everything.</summary>
    public static bool MatchesLevel(string line, string? level)
    {
        if (string.IsNullOrWhiteSpace(level) || string.Equals(level, "all", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (line.TrimStart().StartsWith('{'))
        {
            if (!JsonlLevels.TryGetValue(level, out var names))
            {
                return true;
            }

            return names.Any(name => line.Contains($"\"Level\":\"{name}\"", StringComparison.OrdinalIgnoreCase));
        }

        var tokens = LevelTokens.TryGetValue(level, out var known) ? known : [level.ToUpperInvariant()];
        return tokens.Any(token => line.Contains($"[{token}]", StringComparison.OrdinalIgnoreCase));
    }

    public static bool MatchesContains(string line, string? contains)
        => string.IsNullOrEmpty(contains)
           || line.Contains(contains, StringComparison.OrdinalIgnoreCase);

    public string Foreground => Level switch
    {
        "error" => "#f87171",
        "warn" => "#fbbf24",
        "debug" => "#94a3b8",
        _ => "#e5e7eb",
    };
}
