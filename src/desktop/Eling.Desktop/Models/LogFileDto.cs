using System;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Models;

/// <summary>
/// One rolling log file from GET /api/logs: the name carries the stream and,
/// for an archive, its date; the active file has no date segment.
/// </summary>
public sealed record LogFileDto(
    string Name,
    long SizeBytes,
    DateTimeOffset LastWriteTimeUtc)
{
    private static readonly Regex ArchiveDate = new(@"-(\d{4}-\d{2}-\d{2})\.(?:log|jsonl)$");

    /// <summary>The archive date (YYYY-MM-DD), or null for the active file.</summary>
    public string? DateKey
    {
        get
        {
            var match = ArchiveDate.Match(Name);
            return match.Success ? match.Groups[1].Value : null;
        }
    }

    public bool IsActive => DateKey is null;

    public string ActiveBadge => IsActive ? "active" : "";

    public string SizeDisplay => SizeBytes switch
    {
        >= 1024 * 1024 => $"{SizeBytes / 1024.0 / 1024.0:0.0} MB",
        >= 1024 => $"{SizeBytes / 1024.0:0.0} KB",
        _ => $"{SizeBytes} B"
    };

    public string LastWriteDisplay => LastWriteTimeUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
}
