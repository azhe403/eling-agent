using System.Text.Json;
using Eling.Core.Apiker;
using Eling.Core.Scope;

namespace Eling.Backend.Apiker;

/// <summary>
/// User-scope HTTP/host settings at &lt;data-root&gt;/apiker/config.json.
/// Mirrors the other config stores: private gate, atomic replace, stamp-based
/// refresh, corrupt file degrades to the last good snapshot.
/// </summary>
public sealed class ApikerConfigStore
{
    private const string FileName = "config.json";

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly ILogger<ApikerConfigStore> _logger;

    private ApikerConfig _apikerConfig = new(30, 262144, 5, false, [], [], DateTimeOffset.UtcNow);
    private FileStamp? _fileStamp;

    public ApikerConfigStore(UserScope userScope, ILogger<ApikerConfigStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _filePath = Path.Combine(userScope.ApikerDirectory, FileName);
        Load();
        EnsureTemplate();
        _fileStamp = ReadStamp();
    }

    public ApikerConfig GetConfig()
    {
        lock (_gate)
        {
            RefreshIfStale();
            return _apikerConfig;
        }
    }

    // A token that moves when the file is saved by this host or another one.
    public string ChangeToken()
    {
        lock (_gate)
        {
            var stamp = ReadStamp();
            return stamp is null ? "" : $"{stamp.LastWriteTimeUtc.Ticks}:{stamp.Length}";
        }
    }

    public ApikerConfig Update(Func<ApikerConfig, ApikerConfig> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (_gate)
        {
            RefreshIfStale();
            var next = Sanitize(mutate(_apikerConfig) with { UpdatedAt = DateTimeOffset.UtcNow });
            Write(next);
            _apikerConfig = next;
            _fileStamp = ReadStamp();
            return _apikerConfig;
        }
    }

    private void Load()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllText(_filePath), ApikerJsonContext.Default.ApikerConfig);
            if (loaded is not null) _apikerConfig = Sanitize(loaded);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read Apiker config at {Path}; keeping last good snapshot", _filePath);
        }
    }

    private void EnsureTemplate()
    {
        if (File.Exists(_filePath)) return;
        try
        {
            Write(_apikerConfig);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write Apiker config template at {Path}", _filePath);
        }
    }

    private void RefreshIfStale()
    {
        var current = ReadStamp();
        if (current == _fileStamp) return;
        Load();
        _fileStamp = ReadStamp();
    }

    private FileStamp? ReadStamp()
    {
        try
        {
            var info = new FileInfo(_filePath);
            if (!info.Exists) return null;
            info.Refresh();
            return new FileStamp(info.LastWriteTimeUtc, info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not stamp Apiker config at {Path}", _filePath);
            return _fileStamp;
        }
    }

    private void Write(ApikerConfig config)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var payload = JsonSerializer.Serialize(config, ApikerJsonContext.Default.ApikerConfig);
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, _filePath, overwrite: true);
    }

    private static ApikerConfig Sanitize(ApikerConfig config)
    {
        static List<ApikerHostRule> Clean(IReadOnlyList<ApikerHostRule> rules)
        {
            var result = new List<ApikerHostRule>();
            foreach (var rule in rules)
            {
                if (rule is null || string.IsNullOrWhiteSpace(rule.Host) || rule.Host.Trim() == "*") continue;
                result.Add(rule with { Host = rule.Host.Trim() });
            }
            return result;
        }

        return config with
        {
            DefaultTimeoutSeconds = Math.Max(1, config.DefaultTimeoutSeconds),
            MaxResponseBodyBytes = Math.Max(1, config.MaxResponseBodyBytes),
            MaxRedirects = Math.Clamp(config.MaxRedirects, 0, 20),
            AllowedHosts = Clean(config.AllowedHosts),
            BlockedHosts = Clean(config.BlockedHosts),
            QueryInPath = config.QueryInPath == ApikerQueryInPath.Fields ? ApikerQueryInPath.Fields : ApikerQueryInPath.Keep,
        };
    }

    private sealed record FileStamp(
        DateTime LastWriteTimeUtc,
        long Length);
}
