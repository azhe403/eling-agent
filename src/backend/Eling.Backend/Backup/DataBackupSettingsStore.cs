using System.Text.Json;
using Eling.Core.Backup;
using Eling.Core.Scope;

namespace Eling.Backend.Backup;

/// <summary>
/// The data backup settings at &lt;config&gt;/data-backup.json, plus the one
/// secret they carry. Follows the semantic-judge store: camelCase JSON, atomic
/// replace, stamp-based refresh, and a token that is never returned by the API.
/// </summary>
/// <remarks>
/// <c>ELING_DATA_BACKUP_TOKEN</c> overrides the stored token when set, so an
/// environment can supply the secret without it ever being written to disk.
/// The mirror itself lives at &lt;config-root&gt;/data-backup: a small working
/// copy, not part of the live data store.
/// </remarks>
public sealed class DataBackupSettingsStore
{
    public const string TokenEnvironmentVariable = "ELING_DATA_BACKUP_TOKEN";
    public const int DefaultDebounceSeconds = 30;
    public const int MinDebounceSeconds = 5;
    public const int MaxDebounceSeconds = 600;

    private const string FileName = "data-backup.json";
    private const string MirrorDirectoryName = "data-backup";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly string _mirrorDirectory;
    private readonly ILogger<DataBackupSettingsStore> _logger;

    private DataBackupSettings _dataSettings;
    private DateTime? _stamp;

    public DataBackupSettingsStore(UserScope userScope, ILogger<DataBackupSettingsStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _filePath = Path.Combine(userScope.ConfigDirectory, FileName);
        _mirrorDirectory = Path.Combine(userScope.ConfigRoot, MirrorDirectoryName);
        _dataSettings = Defaults();

        lock (_gate)
        {
            RefreshLocked();
            EnsureTemplateLocked();
        }
    }

    public string MirrorDirectory => _mirrorDirectory;

    public DataBackupSettings Get()
    {
        lock (_gate)
        {
            RefreshLocked();
            return _dataSettings;
        }
    }

    /// <summary>The token to authenticate with: environment first, then the stored secret.</summary>
    public string? ResolveToken()
    {
        var environment = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment))
        {
            return environment;
        }

        var stored = Get().Token;
        return string.IsNullOrEmpty(stored) ? null : stored;
    }

    public DataBackupSettingsView GetView()
    {
        var settings = Get();
        return BuildView(settings);
    }

    /// <summary>
    /// Merges a partial update. Throws <see cref="ArgumentException"/> when the
    /// remote URL is invalid, so the endpoint can answer 400 with the reason.
    /// </summary>
    public DataBackupSettingsView Update(DataBackupSettingsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (_gate)
        {
            RefreshLocked();

            var remoteUrl = _dataSettings.RemoteUrl;
            if (request.RemoteUrl is not null)
            {
                var trimmed = request.RemoteUrl.Trim();
                if (trimmed.Length == 0)
                {
                    remoteUrl = string.Empty;
                }
                else if (!BackupRemoteUrl.TryNormalize(trimmed, out var normalized, out var error))
                {
                    throw new ArgumentException(error ?? "Invalid remote URL.", nameof(request));
                }
                else
                {
                    remoteUrl = normalized;
                }
            }

            var token = _dataSettings.Token;
            if (request.ClearToken == true)
            {
                token = string.Empty;
            }
            else if (!string.IsNullOrEmpty(request.Token))
            {
                token = request.Token.Trim();
            }

            _dataSettings = new DataBackupSettings(
                remoteUrl,
                token,
                request.Enabled ?? _dataSettings.Enabled,
                request.DebounceSeconds is int seconds
                    ? Math.Clamp(seconds, MinDebounceSeconds, MaxDebounceSeconds)
                    : _dataSettings.DebounceSeconds);

            WriteLocked(_dataSettings);
            return BuildView(_dataSettings);
        }
    }

    private DataBackupSettingsView BuildView(DataBackupSettings settings)
    {
        var environmentToken = !string.IsNullOrWhiteSpace(
            Environment.GetEnvironmentVariable(TokenEnvironmentVariable));
        return new DataBackupSettingsView(
            settings.RemoteUrl,
            environmentToken || !string.IsNullOrEmpty(settings.Token),
            environmentToken,
            settings.Enabled,
            settings.DebounceSeconds,
            _mirrorDirectory,
            settings.IsConfigured);
    }

    private static DataBackupSettings Defaults()
        => new(string.Empty, string.Empty, true, DefaultDebounceSeconds);

    private void RefreshLocked()
    {
        DateTime? stamp;
        try
        {
            var info = new FileInfo(_filePath);
            stamp = info.Exists ? info.LastWriteTimeUtc : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not stamp data backup settings at {Path}", _filePath);
            return;
        }

        if (stamp == _stamp)
        {
            return;
        }

        _stamp = stamp;
        if (stamp is null)
        {
            return;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize<DataBackupSettings>(
                File.ReadAllText(_filePath),
                JsonOptions);
            if (loaded is not null)
            {
                _dataSettings = new DataBackupSettings(
                    loaded.RemoteUrl?.Trim() ?? string.Empty,
                    loaded.Token ?? string.Empty,
                    loaded.Enabled,
                    Math.Clamp(loaded.DebounceSeconds, MinDebounceSeconds, MaxDebounceSeconds));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read data backup settings at {Path}; keeping the last good values", _filePath);
        }
    }

    private void EnsureTemplateLocked()
    {
        if (File.Exists(_filePath))
        {
            return;
        }

        try
        {
            WriteLocked(_dataSettings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write the data backup settings template at {Path}", _filePath);
        }
    }

    private void WriteLocked(DataBackupSettings settings)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, _filePath, overwrite: true);

        var info = new FileInfo(_filePath);
        _stamp = info.Exists ? info.LastWriteTimeUtc : null;
    }
}
