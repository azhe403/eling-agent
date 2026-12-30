using System.Globalization;
using System.Text.Json;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Remembers that the user chose "Later" on the current local day, so update offers
/// stay silent until the day changes. Stored at <c>&lt;user-scope&gt;/config/update-snooze.json</c>;
/// read on every query so every process sees the same choice. A missing or corrupt
/// file means not snoozed.
/// </summary>
public sealed class UpdateSnoozeStore
{
    /// <summary>File name under the user-scope config directory.</summary>
    public const string FileName = "update-snooze.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly ILogger<UpdateSnoozeStore> _logger;
    private readonly TimeProvider _time;

    public UpdateSnoozeStore(UserScope userScope, ILogger<UpdateSnoozeStore> logger, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);

        _filePath = Path.Combine(userScope.ConfigDirectory, FileName);
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Whether the user chose "Later" on the current local day.</summary>
    public bool IsSnoozedToday()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return false;
            }

            var record = JsonSerializer.Deserialize<UpdateSnoozeRecord>(File.ReadAllText(_filePath));
            return record is not null && string.Equals(record.LocalDate, TodayKey(), StringComparison.Ordinal);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the update snooze from {Path}", _filePath);
            return false;
        }
    }

    /// <summary>Records "Later" for the current local day; returns false when the write failed.</summary>
    public bool SnoozeToday()
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var record = new UpdateSnoozeRecord { LocalDate = TodayKey() };
            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(tempPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write the update snooze to {Path}", _filePath);
            return false;
        }
    }

    private string TodayKey()
        => DateOnly.FromDateTime(_time.GetLocalNow().DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
