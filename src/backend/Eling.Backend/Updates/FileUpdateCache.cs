using System.Text.Json;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Persisted update-check snapshot at <c>&lt;user-scope&gt;/config/update-check.json</c>.
/// Follows the config-store conventions: snake_case indented JSON, atomic
/// temp-then-move writes, and a corrupt or missing file degrading to "unknown"
/// instead of ever throwing.
/// </summary>
public sealed class FileUpdateCache
{
    private const string FileName = "update-check.json";

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly ILogger<FileUpdateCache> _logger;
    private UpdateStatus? _updateStatus;
    private DateTime _loadedWriteUtc;
    private long _loadedLength = -1;

    public FileUpdateCache(UserScope userScope, ILogger<FileUpdateCache> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _filePath = Path.Combine(userScope.ConfigDirectory, FileName);
        Load();
    }

    /// <summary>Last persisted status, reloaded when the file changed on disk; <c>null</c> when never checked.</summary>
    public UpdateStatus? GetStatus()
    {
        lock (_gate)
        {
            ReloadIfChanged();
            return _updateStatus;
        }
    }

    /// <summary>Persists the status to disk and, only on success, to memory.</summary>
    public void SaveStatus(UpdateStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);

        lock (_gate)
        {
            if (Write(status))
            {
                _updateStatus = status;
                RememberFileStamp();
            }
        }
    }

    /// <summary>Another process may have written the file; reload when its stamp moved.</summary>
    private void ReloadIfChanged()
    {
        if (!File.Exists(_filePath))
        {
            return;
        }

        var info = new FileInfo(_filePath);
        if (info.LastWriteTimeUtc != _loadedWriteUtc || info.Length != _loadedLength)
        {
            Load();
        }
    }

    private void RememberFileStamp()
    {
        var info = new FileInfo(_filePath);
        _loadedWriteUtc = info.LastWriteTimeUtc;
        _loadedLength = info.Length;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return;
            }

            // Stamp before reading so a write racing the read triggers another reload.
            RememberFileStamp();
            var status = JsonSerializer.Deserialize<UpdateStatus>(
                File.ReadAllText(_filePath),
                FileUpdateJsonContext.Default.UpdateStatus);
            if (status is not null)
            {
                _updateStatus = status;
            }
        }
        catch (Exception ex)
        {
            // A corrupt cache must not take the backend down: behave as if
            // never checked, which simply delays the offer until next time.
            _logger.LogWarning(ex, "Failed to read update cache from {Path}", _filePath);
        }
    }

    private bool Write(UpdateStatus status)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _filePath + ".tmp";
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(status, FileUpdateJsonContext.Default.UpdateStatus));
            File.Move(tempPath, _filePath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write update cache to {Path}", _filePath);
            return false;
        }
    }
}
