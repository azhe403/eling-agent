using System.Text.Json;
using Eling.Core.Scope;
using Eling.Core.Skill.Storage;

namespace Eling.Core.Skill.Store;

/// <summary>
/// The user's skill-store repository list, persisted as JSON at
/// <c>&lt;dataDir&gt;/skill-store.json</c>; fetched snapshots live under
/// <c>&lt;dataDir&gt;/skill-store/&lt;key&gt;/</c>. Writes are serialized and
/// atomic (temp file, then move). No credentials are ever stored here.
/// </summary>
public sealed class SkillStoreConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _configPath;

    public SkillStoreConfigStore(string? configPath = null)
    {
        _configPath = Path.GetFullPath(configPath
            ?? Path.Combine(ElingPaths.ResolveDataDir(null, null, null), "skill-store.json"));
    }

    public string ConfigPath => _configPath;

    public string CacheRoot => Path.Combine(Path.GetDirectoryName(_configPath)!, "skill-store");

    public string ResolveCachePath(string key) => Path.Combine(CacheRoot, key);

    public async Task<IReadOnlyList<SkillStoreRepository>> ListAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await ReadUnlockedAsync(ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The checks an add would make, without writing: valid, and neither the
    /// key nor the URL is configured yet. Callers run it before any network
    /// work so a repository that is already there is refused at once.
    /// </summary>
    public async Task EnsureCanAddAsync(SkillStoreRepository repository, CancellationToken ct = default)
    {
        Validate(repository);
        await _gate.WaitAsync(ct);
        try
        {
            EnsureNotConfigured((await ReadUnlockedAsync(ct)).ToList(), repository);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillStoreRepository> AddAsync(SkillStoreRepository repository, CancellationToken ct = default)
    {
        Validate(repository);
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ReadUnlockedAsync(ct)).ToList();
            EnsureNotConfigured(list, repository);

            list.Add(repository);
            await WriteUnlockedAsync(list, ct);
            return repository;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SkillStoreRepository> UpdateAsync(SkillStoreRepository repository, CancellationToken ct = default)
    {
        Validate(repository);
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ReadUnlockedAsync(ct)).ToList();
            var index = list.FindIndex(r => string.Equals(r.Key, repository.Key, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                throw new SkillNotFoundException($"No store repository named '{repository.Key}' exists.");
            }

            EnsureUrlIsUnique(list, repository, excludingIndex: index);

            list[index] = repository;
            await WriteUnlockedAsync(list, ct);
            return repository;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> RemoveAsync(string key, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        await _gate.WaitAsync(ct);
        try
        {
            var list = (await ReadUnlockedAsync(ct)).ToList();
            var removed = list.RemoveAll(r => string.Equals(r.Key, key, StringComparison.OrdinalIgnoreCase));
            if (removed == 0)
            {
                return false;
            }

            await WriteUnlockedAsync(list, ct);
            return true;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void EnsureNotConfigured(List<SkillStoreRepository> list, SkillStoreRepository repository)
    {
        if (list.Any(r => string.Equals(r.Key, repository.Key, StringComparison.OrdinalIgnoreCase)))
        {
            throw new SkillConflictException($"A store repository named '{repository.Key}' already exists.");
        }

        EnsureUrlIsUnique(list, repository, excludingIndex: -1);
    }

    /// <summary>
    /// Refuses a second repository entry pointing at the same URL. Two keys
    /// for one repository produce duplicate store snapshots and duplicated
    /// installs, so URL is the identity here, not the key.
    /// </summary>
    private static void EnsureUrlIsUnique(
        IReadOnlyList<SkillStoreRepository> list, SkillStoreRepository repository, int excludingIndex)
    {
        var normalized = NormalizeUrl(repository.Url);
        for (var i = 0; i < list.Count; i++)
        {
            if (i == excludingIndex)
            {
                continue;
            }

            if (string.Equals(NormalizeUrl(list[i].Url), normalized, StringComparison.OrdinalIgnoreCase))
            {
                throw new SkillConflictException(
                    $"The repository '{list[i].Url}' is already configured as '{list[i].Key}'.");
            }
        }
    }

    /// <summary>Trimmed URL without a trailing ".git" or slashes, for identity comparison.</summary>
    private static string NormalizeUrl(string url)
    {
        var trimmed = url.Trim().TrimEnd('/');
        if (trimmed.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.TrimEnd('/');
    }

    private static void Validate(SkillStoreRepository repository)    {
        ArgumentNullException.ThrowIfNull(repository);
        if (!Skill.ValidateName(repository.Key))
        {
            throw new SkillValidationException("Store repository key must be lowercase kebab-case (^[a-z0-9]+(-[a-z0-9]+)*$).");
        }

        if (!IsAllowedUrl(repository.Url))
        {
            throw new SkillValidationException("Store repository URL must be an https:// URL or an absolute local path.");
        }
    }

    private static bool IsAllowedUrl(string? url) =>
        !string.IsNullOrWhiteSpace(url)
        && (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(url));

    /// <summary>
    /// Synchronous read for sync callers (the scanner's source provider needs
    /// the roots without an async hop). The file is small.
    /// </summary>
    public IReadOnlyList<SkillStoreRepository> List()
        => File.Exists(_configPath) ? Parse(File.ReadAllText(_configPath)) : [];

    private async Task<IReadOnlyList<SkillStoreRepository>> ReadUnlockedAsync(CancellationToken ct)
        => File.Exists(_configPath) ? Parse(await File.ReadAllTextAsync(_configPath, ct)) : [];

    private IReadOnlyList<SkillStoreRepository> Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<SkillStoreRepository>>(json, JsonOptions) ?? [];
        }
        catch (JsonException ex)
        {
            throw new SkillValidationException(
                $"The skill store configuration at '{_configPath}' is not valid JSON: {ex.Message}", ex);
        }
    }

    private async Task WriteUnlockedAsync(List<SkillStoreRepository> list, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(_configPath)!;
        Directory.CreateDirectory(directory);
        var temp = _configPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, JsonOptions), ct);
        File.Move(temp, _configPath, overwrite: true);
    }
}
