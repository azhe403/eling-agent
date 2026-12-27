using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Models;

/// <summary>The name and size a binary response gets.</summary>
public static class ApikerDownload
{
    /// <summary>A byte count a person can read: 12 B, 1.5 KB, 256 KB, 2.3 MB.</summary>
    public static string FormatBytes(long count)
    {
        if (count < 1024) return $"{count} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = count / 1024d;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value >= 100 ? $"{Math.Round(value)} {units[unit]}" : $"{value:0.#} {units[unit]}";
    }

    private static readonly Dictionary<string, string> DownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/gzip"] = "gz",
        ["application/json"] = "json",
        ["application/pdf"] = "pdf",
        ["application/x-gzip"] = "gz",
        ["application/x-tar"] = "tar",
        ["application/xml"] = "xml",
        ["application/zip"] = "zip",
        ["text/css"] = "css",
        ["text/csv"] = "csv",
        ["text/html"] = "html",
        ["text/plain"] = "txt",
    };

    /// <summary>The name a download gets: the server's, else one made from the type and status.</summary>
    public static string FileNameFor(string? contentDisposition, string? contentType, int statusCode)
    {
        var disposition = contentDisposition ?? "";
        var star = Regex.Match(disposition, @"filename\*\s*=\s*(?:UTF-8'')?([^;]+)", RegexOptions.IgnoreCase);
        var plain = Regex.Match(disposition, @"filename\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
        var named = (star.Success ? star.Groups[1].Value : plain.Success ? plain.Groups[1].Value : "").Trim();
        if (named.Length > 0) return Uri.UnescapeDataString(named);

        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (!DownloadExtensions.TryGetValue(type, out var extension))
        {
            extension = type.StartsWith("image/", StringComparison.Ordinal)
                ? type["image/".Length..].Split('+')[0]
                : "bin";
        }

        return $"response-{statusCode}.{extension}";
    }

    // ---- Presets -----------------------------------------------------------------
}
