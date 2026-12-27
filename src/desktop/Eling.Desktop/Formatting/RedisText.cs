using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Eling.Desktop.Formatting;

/// <summary>How the Redis panel writes TTLs, reads a typed command and protects a prefix.</summary>
public static class RedisText
{
    /// <summary>The time left, or the moment of expiry when <paramref name="asDate"/> is set.</summary>
    public static string Ttl(long ttlSeconds, DateTimeOffset? expiresAt, DateTimeOffset now, bool asDate)
    {
        if (expiresAt is not { } expiry)
        {
            if (ttlSeconds <= 0) return ttlSeconds == 0 ? "expired" : "no ttl";
            return asDate ? Moment(now.AddSeconds(ttlSeconds)) : Clock(ttlSeconds);
        }

        if (asDate) return Moment(expiry);
        var left = (long)Math.Floor((expiry - now).TotalSeconds);
        return left <= 0 ? "expired" : Clock(left);
    }

    public static string CachedAsOf(bool fromCache, DateTimeOffset? cachedAt) =>
        !fromCache ? "" : cachedAt is { } at ? $"cached as of {Moment(at)}" : "cached";

    /// <summary>Makes a prefix literal inside a Redis MATCH pattern.</summary>
    public static string EscapeGlob(string prefix)
    {
        var builder = new StringBuilder(prefix.Length);
        foreach (var character in prefix)
        {
            if (character is '*' or '?' or '[' or ']' or '\\') builder.Append('\\');
            builder.Append(character);
        }

        return builder.ToString();
    }

    /// <summary>Splits a command line at spaces; quotes keep spaces inside one argument.</summary>
    public static List<string> SplitCommand(string line)
    {
        var parts = new List<string>();
        var builder = new StringBuilder();
        var quote = '\0';
        var hasPart = false;
        foreach (var character in line)
        {
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
                else builder.Append(character);
            }
            else if (character is '"' or '\'')
            {
                quote = character;
                hasPart = true;
            }
            else if (char.IsWhiteSpace(character))
            {
                if (hasPart || builder.Length > 0) parts.Add(builder.ToString());
                builder.Clear();
                hasPart = false;
            }
            else
            {
                builder.Append(character);
            }
        }

        if (hasPart || builder.Length > 0) parts.Add(builder.ToString());
        return parts;
    }

    private static string Moment(DateTimeOffset at) => at.ToLocalTime().ToString("MMM dd, HH:mm", CultureInfo.InvariantCulture);

    private static string Clock(long seconds) => $"{seconds / 3600}h {seconds % 3600 / 60}m {seconds % 60:00}s";
}
