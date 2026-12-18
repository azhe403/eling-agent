using System.Text.Json;
using Eling.Core.Apiker;
using Eling.Core.Scope;

namespace Eling.Backend.Apiker;

/// <summary>
/// Persists the whole Apiker workspace under &lt;data-root&gt;/apiker/.
/// Writes are temp-file + move/replace; reads refresh on a file stamp so the
/// dashboard and each MCP host see one another's changes. A corrupt index
/// degrades to the last good snapshot and is left untouched for inspection.
/// </summary>
public sealed class JsonApikerStore
{
    private const string IndexFileName = "apiker.json";
    private const string PayloadDirectory = "payloads";

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _filePath;
    private readonly ILogger<JsonApikerStore> _logger;

    private ApikerSnapshot _apikerSnapshot = new([], [], [], [], []);
    private FileStamp? _fileStamp;

    public JsonApikerStore(UserScope userScope, ILogger<JsonApikerStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _directory = userScope.ApikerDirectory;
        _filePath = Path.Combine(_directory, IndexFileName);
        Load();
        EnsureTemplate();
        _fileStamp = ReadStamp();
    }

    /// <summary>The directory holding the index, the payloads and the approval queue.</summary>
    public string StorageDirectory => _directory;

    public ApikerSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            RefreshIfStale();
            return _apikerSnapshot;
        }
    }

    /// <summary>
    /// Changes whenever the index file does, whichever process wrote it. Lets a
    /// push channel notice another host's edits without reading the whole file.
    /// </summary>
    public string ChangeToken()
    {
        lock (_gate)
        {
            var stamp = ReadStamp();
            return stamp is null ? "" : $"{stamp.LastWriteTimeUtc.Ticks}:{stamp.Length}";
        }
    }

    public ApikerSnapshot Update(Func<ApikerSnapshot, ApikerSnapshot> mutate)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        lock (_gate)
        {
            RefreshIfStale();
            var next = Sanitize(mutate(_apikerSnapshot));
            Write(next);
            _apikerSnapshot = next;
            _fileStamp = ReadStamp();
            return _apikerSnapshot;
        }
    }

    public Task<string> ReadPayloadAsync(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return File.ReadAllTextAsync(PayloadPath(id), ct);
    }

    public async Task WritePayloadAsync(string id, string content, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(content);
        Directory.CreateDirectory(Path.Combine(_directory, PayloadDirectory));
        var path = PayloadPath(id);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, content, ct);
        File.Move(temp, path, overwrite: true);
    }

    public void DeletePayload(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var path = PayloadPath(id);
        if (File.Exists(path)) File.Delete(path);
    }

    private string PayloadPath(string id) => Path.Combine(_directory, PayloadDirectory, id + ".json");

    private void Load()
    {
        if (!File.Exists(_filePath)) return;
        try
        {
            var loaded = JsonSerializer.Deserialize(File.ReadAllText(_filePath), ApikerJsonContext.Default.ApikerSnapshot);
            if (loaded is not null) _apikerSnapshot = Sanitize(loaded);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read Apiker index at {Path}; keeping last good snapshot", _filePath);
        }
    }

    private void EnsureTemplate()
    {
        if (File.Exists(_filePath)) return;
        try
        {
            Write(_apikerSnapshot);
            _logger.LogInformation("Created Apiker index template at {Path}", _filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write Apiker index template at {Path}", _filePath);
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
            _logger.LogWarning(ex, "Could not stamp Apiker index at {Path}", _filePath);
            return _fileStamp;
        }
    }

    private void Write(ApikerSnapshot snapshot)
    {
        Directory.CreateDirectory(_directory);
        var payload = JsonSerializer.Serialize(snapshot, ApikerJsonContext.Default.ApikerSnapshot);
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, payload);
        File.Move(temp, _filePath, overwrite: true);
    }

    private ApikerSnapshot Sanitize(ApikerSnapshot snapshot)
    {
        var modules = snapshot.Modules
            .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Name))
            .Select(m => m with { Name = m.Name.Trim() })
            .ToList();
        var validIds = modules.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);

        return snapshot with
        {
            Modules = modules,
            Requests = snapshot.Requests
                .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Name) && validIds.Contains(r.ModuleId))
                .Select(NormalizeRequestName)
                .ToList(),
            Environments = snapshot.Environments
                .Where(e => e is not null && validIds.Contains(e.ModuleId))
                .ToList(),
            SpecSources = snapshot.SpecSources
                .Where(s => s is not null && validIds.Contains(s.ModuleId))
                .ToList(),
            ScratchEntries = snapshot.ScratchEntries
                .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name))
                .ToList(),
        };
    }

    /// <summary>
    /// Strips a leading method from an old request name. The stripped name is
    /// what the next write persists, so this is a one-way migration that needs
    /// no write of its own at load. A generated request that had no operation
    /// id keeps its old name there: a later reimport still matches it by id
    /// instead of replacing it and losing its presets.
    /// </summary>
    private static ApikerRequest NormalizeRequestName(ApikerRequest request)
    {
        var name = request.Name.Trim();
        var stripped = ApikerRequestName.StripMethodPrefix(name);
        return request with
        {
            Name = stripped,
            OperationId = stripped != name && request.OperationId is null && request.Source == "openapi"
                ? name
                : request.OperationId,
        };
    }

    private sealed record FileStamp(
        DateTime LastWriteTimeUtc,
        long Length);
}
