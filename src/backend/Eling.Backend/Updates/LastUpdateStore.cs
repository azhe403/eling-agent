using System.Text.Json;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Updates;

/// <summary>
/// Persisted outcome of the last self-update. Follows the config-store
/// conventions: snake_case JSON, atomic temp-then-move writes, and a corrupt or
/// missing file degrading to "unknown" instead of throwing.
/// </summary>
public sealed class LastUpdateStore
{
    /// <summary>File name under the user-scope config directory.</summary>
    public const string FileName = "last-update.json";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _filePath;
    private readonly ILogger<LastUpdateStore> _logger;

    public LastUpdateStore(UserScope userScope, ILogger<LastUpdateStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);

        _filePath = Path.Combine(userScope.ConfigDirectory, FileName);
        _logger = logger;
    }

    /// <summary>Absolute path of the marker file.</summary>
    public string FilePath => _filePath;

    /// <summary>The last recorded outcome, or <c>null</c> when unknown.</summary>
    public LastUpdateRecord? Read()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            return JsonSerializer.Deserialize<LastUpdateRecord>(File.ReadAllText(_filePath));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to read the last-update marker from {Path}", _filePath);
            return null;
        }
    }

    /// <summary>Atomically persists the outcome; a failed write is logged, not thrown.</summary>
    public void Write(LastUpdateRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _filePath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(tempPath, _filePath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write the last-update marker to {Path}", _filePath);
        }
    }
}
