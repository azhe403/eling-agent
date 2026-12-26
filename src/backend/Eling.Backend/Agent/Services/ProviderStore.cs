using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Backend.Dtos;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// The ordered chat providers, kept in one file that several Eling processes may share. A change is
/// written first and becomes visible only when that worked.
/// </summary>
public sealed class ProviderStore
{
    private const string FileName = "agent-providers.json";
    private const string LegacyFileName = "agent-provider.json";
    private const string DefaultName = "Default";

    /// <summary>Equals no content of a file, so the next call reads it again.</summary>
    private const string Unread = "\0";

    private static JsonSerializerOptions JsonOptions => JsonDefaults.Shared;

    private readonly string _filePath;
    private readonly string _legacyFilePath;
    private readonly ILogger<ProviderStore> _logger;
    private readonly object _gate = new();

    private ProviderList _providerList = new();
    /// <summary>The content the list came from; null when there was no file.</summary>
    private string? _fileText;
    private FileStream? _fileLock;
    private bool _isUnreadable;

    public ProviderStore(string dataDir, ILogger<ProviderStore> logger, string? legacyDataDir = null)
    {
        _logger = logger;
        _filePath = Path.Combine(dataDir, FileName);
        _legacyFilePath = Path.Combine(dataDir, LegacyFileName);
        if (!string.IsNullOrWhiteSpace(legacyDataDir))
        {
            StoreMigration.MoveFileIfNeeded(_legacyFilePath, Path.Combine(legacyDataDir, LegacyFileName), _logger, "provider config");
        }

        lock (_gate)
        {
            Load();
        }
    }

    public ProviderList GetList()
    {
        lock (_gate)
        {
            return Refresh();
        }
    }

    /// <summary>The list for the settings, where a damaged file must not look like an empty list.</summary>
    /// <exception cref="ProviderStoreException">The file cannot be read.</exception>
    public ProviderList GetReadableList()
    {
        lock (_gate)
        {
            var list = Refresh();
            return _isUnreadable ? throw new ProviderStoreException($"The provider list cannot be read. Repair or remove {_filePath}.") : list;
        }
    }

    public ProviderProfile Create(CreateProviderProfileRequest request)
    {
        return Change(list =>
        {
            var kind = ProviderKindWire.Parse(request.Kind)
                ?? throw new ProviderRequestException($"Unknown provider kind. Use {ProviderKindWire.Api} or {ProviderKindWire.ClaudeCode}.");
            ProviderInput.EnsureFits(kind, request.BaseUrl, request.ApiKey, request.ProgramPath);
            var profile = new ProviderProfile
            {
                Id = LlmProviderId.NewId(),
                Name = ProviderInput.Name(request.Name, list.Profiles),
                Kind = kind,
                Enabled = request.Enabled ?? true,
                BaseUrl = ProviderInput.BaseUrl(request.BaseUrl),
                Model = ProviderInput.Clean(request.Model),
                ApiKey = ProviderInput.ApiKey(request.ApiKey),
                ProgramPath = ProviderInput.ProgramPath(request.ProgramPath)
            };
            Replace(list with { Profiles = [.. list.Profiles, profile] });
            return profile;
        });
    }

    /// <summary>Applies the values that were sent. Returns null when there is no such profile.</summary>
    public ProviderProfile? Update(LlmProviderId id, UpdateProviderProfileRequest request)
    {
        return Change(list =>
        {
            if (list.Find(id) is not { } profile)
            {
                return null;
            }

            if (request.Kind is not null && ProviderKindWire.Parse(request.Kind) != profile.Kind)
            {
                throw new ProviderRequestException("The kind of a provider cannot change. Add a new provider instead.");
            }

            ProviderInput.EnsureFits(profile.Kind, request.BaseUrl, request.ApiKey, request.ProgramPath);
            var baseUrl = request.BaseUrl is null ? profile.BaseUrl : ProviderInput.BaseUrl(request.BaseUrl);
            if (baseUrl is null && profile.BaseUrl is not null)
            {
                throw new ProviderRequestException("The base URL cannot be empty.");
            }

            var updated = profile with
            {
                Name = request.Name is null ? profile.Name : ProviderInput.Name(request.Name, list.Profiles.Where(other => other.Id != id)),
                Enabled = request.Enabled ?? profile.Enabled,
                BaseUrl = baseUrl,
                Model = request.Model is null ? profile.Model : ProviderInput.Clean(request.Model),
                ApiKey = ProviderInput.ApiKey(request.ApiKey) ?? ProviderInput.KeyFor(profile, baseUrl),
                ProgramPath = UpdatedProgramPath(profile, request.ProgramPath),
                ManualContextSizes = request.ManualContextSizes is null ? profile.ManualContextSizes : ProviderInput.ContextSizes(profile.Kind, request.ManualContextSizes),
                HiddenModels = request.HiddenModels is null ? profile.HiddenModels : ProviderInput.HiddenModels(request.HiddenModels)
            };
            Replace(WithProfile(list, updated));
            return updated;
        });
    }

    public bool Delete(LlmProviderId id)
    {
        return Change(list =>
        {
            if (list.Find(id) is null)
            {
                return false;
            }

            Replace(list with { Profiles = [.. list.Profiles.Where(profile => profile.Id != id)] });
            return true;
        });
    }

    public void Reorder(IReadOnlyList<string>? ids)
    {
        Change(list =>
        {
            var ordered = (ids ?? [])
                .Select(id => LlmProviderId.TryParse(id, out var parsed) ? list.Find(parsed) : null)
                .OfType<ProviderProfile>()
                .DistinctBy(profile => profile.Id)
                .ToList();
            if (ordered.Count != list.Profiles.Count || ordered.Count != (ids?.Count ?? 0))
            {
                throw new ProviderRequestException("The provider list has changed. Reload it and try again.", isConflict: true);
            }

            return Replace(list with { Profiles = ordered });
        });
    }

    /// <summary>Does nothing when the profile was removed while its models were fetched.</summary>
    /// <param name="id">The profile.</param>
    /// <param name="models">The names of its models.</param>
    /// <param name="described">The same models with their context sizes; null keeps the sizes known so far.</param>
    /// <param name="estimates">Likely sizes of these models; null keeps the estimates made so far.</param>
    public void SetModelsCached(
        LlmProviderId id,
        IReadOnlyList<string> models,
        IReadOnlyList<ProviderModel>? described = null,
        IReadOnlyDictionary<string, long>? estimates = null)
    {
        var sizes = described?
            .Where(model => model.ContextSize is not null)
            .DistinctBy(model => model.Id)
            .ToDictionary(model => model.Id, model => model.ContextSize!.Value);
        Change(list => list.Find(id) is { } profile
            ? Replace(WithProfile(list, profile with
            {
                ModelsCached = [.. models],
                ContextSizes = sizes ?? profile.ContextSizes,
                EstimatedContextSizes = estimates ?? profile.EstimatedContextSizes
            }))
            : list);
    }

    /// <summary>Keeps what is known so far when Claude Code did not answer this time.</summary>
    public void SetClaudeModels(LlmProviderId id, ClaudeCodeModels models)
    {
        Change(list => list.Find(id) is { } profile
            ? Replace(WithProfile(list, profile with
            {
                ModelsCached = models.Labels.Count == 0 && profile.ModelsCached.Count > 0 ? profile.ModelsCached : [.. models.Names],
                ContextSizes = models.ContextSizes.Count == 0 ? profile.ContextSizes : Merge(profile.ContextSizes, models.ContextSizes),
                ModelLabels = models.Labels.Count == 0 ? profile.ModelLabels : models.Labels
            }))
            : list);
    }

    /// <summary>Remembers what a model reported about itself. Saves only a new value.</summary>
    public void SetContextSize(LlmProviderId id, string? model, long size) =>
        AddContextSizes(id, new Dictionary<string, long> { [model ?? string.Empty] = size });

    /// <summary>Adds sizes to the known ones. Saves only new values.</summary>
    public void AddContextSizes(LlmProviderId id, IReadOnlyDictionary<string, long> sizes)
    {
        if (GetList().Find(id) is not { } known
            || sizes.All(size => known.ContextSizes?.TryGetValue(size.Key, out var current) == true && current == size.Value))
        {
            return;
        }

        Change(list => list.Find(id) is { } profile
            ? Replace(WithProfile(list, profile with
            {
                ContextSizes = Merge(profile.ContextSizes, sizes)
            }))
            : list);
    }

    /// <summary>The single provider that older clients see.</summary>
    public ProviderView GetView()
    {
        var profile = GetList().FindLegacy();
        return new ProviderView(
            profile?.BaseUrl,
            profile?.Model,
            !string.IsNullOrEmpty(profile?.ApiKey),
            [.. profile?.ModelsCached ?? []]);
    }

    /// <summary>Changes the single provider that older clients see, and creates it when there is none.</summary>
    public void Update(string? baseUrl, string? model, string? apiKey)
    {
        Change(list =>
        {
            var existing = list.FindLegacy();
            var profile = existing ?? new ProviderProfile { Id = LlmProviderId.NewId(), Name = UnusedDefaultName(list) };
            var updated = profile with
            {
                BaseUrl = baseUrl ?? profile.BaseUrl,
                Model = model ?? profile.Model,
                ApiKey = ProviderInput.ApiKey(apiKey) ?? ProviderInput.KeyFor(profile, baseUrl ?? profile.BaseUrl)
            };
            return Replace(existing is null
                ? list with { Profiles = [.. list.Profiles, updated] }
                : WithProfile(list, updated));
        });
    }

    public bool TryGetConfig(out string baseUrl, out string? model, out string? apiKey)
    {
        var profile = GetList().FindLegacy();
        if (profile is null || string.IsNullOrWhiteSpace(profile.BaseUrl))
        {
            baseUrl = string.Empty;
            model = null;
            apiKey = null;
            return false;
        }

        baseUrl = profile.BaseUrl;
        model = profile.Model;
        apiKey = profile.ApiKey;
        return true;
    }

    /// <summary>An unchanged path is not checked again, so a profile stays editable after its program was removed.</summary>
    private static string? UpdatedProgramPath(ProviderProfile profile, string? requested) =>
        requested is null || ProviderInput.Clean(requested) == profile.ProgramPath
            ? profile.ProgramPath
            : ProviderInput.ProgramPath(requested);

    private static Dictionary<string, long> Merge(IReadOnlyDictionary<string, long>? known, IReadOnlyDictionary<string, long> added) =>
        new((known ?? new Dictionary<string, long>()).Where(size => !added.ContainsKey(size.Key)).Concat(added));

    private static ProviderList WithProfile(ProviderList list, ProviderProfile updated) =>
        list with { Profiles = [.. list.Profiles.Select(profile => profile.Id == updated.Id ? updated : profile)] };

    private static string UnusedDefaultName(ProviderList list)
    {
        var name = DefaultName;
        for (var number = 2; list.Profiles.Any(profile => string.Equals(profile.Name, name, StringComparison.OrdinalIgnoreCase)); number++)
        {
            name = $"{DefaultName} {number}";
        }

        return name;
    }

    /// <summary>Holds the file lock from reading to saving, so no other process can save in between.</summary>
    private T Change<T>(Func<ProviderList, T> change)
    {
        lock (_gate)
        {
            return WithFileLock(() => change(Refresh()));
        }
    }

    /// <summary>A load inside a change imports the legacy file, and then the lock is already held.</summary>
    private T WithFileLock<T>(Func<T> action)
    {
        if (_fileLock is not null)
        {
            return action();
        }

        _fileLock = ProviderFileLock.Acquire(_filePath, _logger);
        try
        {
            return action();
        }
        finally
        {
            _fileLock.Dispose();
            _fileLock = null;
        }
    }

    /// <summary>
    /// Picks up what another Eling process, or the user, has written since the last call. A file that
    /// cannot be read keeps the last known list and blocks saving, so it is never overwritten.
    /// </summary>
    private ProviderList Refresh()
    {
        try
        {
            var text = ReadText();
            if (text is null && _fileText is not null)
            {
                Load();
            }
            else if (text != _fileText)
            {
                // Kept also when it is damaged, so the same damage is reported once.
                _fileText = text;
                _isUnreadable = true;
                _providerList = Parse(text!);
                _isUnreadable = false;
            }
        }
        catch (JsonException ex)
        {
            _logger.LogError(ex, "The provider list {Path} is damaged; it is kept and nothing is saved until it is repaired or removed", _filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The provider list {Path} could not be read; the next request tries again", _filePath);
            _fileText = Unread;
            _isUnreadable = true;
        }

        return _providerList;
    }

    private void Load()
    {
        _providerList = new ProviderList();
        _fileText = null;
        _isUnreadable = false;
        if (File.Exists(_filePath))
        {
            Refresh();
            return;
        }

        if (ReadLegacyProfile() is { } profile)
        {
            ImportLegacy(profile);
        }
    }

    private static ProviderList Parse(string text)
    {
        var list = JsonSerializer.Deserialize<ProviderList>(text, JsonOptions)
            ?? throw new JsonException("The file is empty.");
        if (list.Version != ProviderList.CurrentVersion)
        {
            throw new JsonException($"Version {list.Version} is not supported.");
        }

        if (list.Profiles is null || list.Profiles.Any(profile => profile is null || profile.Id == default))
        {
            throw new JsonException("The file has a profile without an id.");
        }

        return list with
        {
            Profiles = [.. list.Profiles.Select(profile => profile with { Name = profile.Name ?? string.Empty, ModelsCached = profile.ModelsCached ?? [] })]
        };
    }

    /// <summary>Takes over the single provider of older versions. Their file stays as it is, because they may still use it.</summary>
    private void ImportLegacy(ProviderProfile profile)
    {
        try
        {
            WithFileLock(() =>
            {
                // Another process can have imported it while this one waited, under another id.
                return File.Exists(_filePath) ? Refresh() : Replace(new ProviderList { Profiles = [profile] });
            });
            _logger.LogInformation("The provider from {Path} is taken over", _legacyFilePath);
        }
        catch (ProviderStoreException ex)
        {
            _logger.LogWarning(ex, "The imported provider is used, but could not be saved yet");
            _providerList = new ProviderList { Profiles = [profile] };
        }
    }

    private ProviderProfile? ReadLegacyProfile()
    {
        try
        {
            var legacy = File.Exists(_legacyFilePath)
                ? JsonSerializer.Deserialize<LegacyDocument>(File.ReadAllText(_legacyFilePath), JsonOptions)
                : null;
            return legacy is null || (ProviderInput.Clean(legacy.BaseUrl) ?? ProviderInput.Clean(legacy.Model) ?? ProviderInput.Clean(legacy.ApiKey)) is null
                ? null
                : new ProviderProfile
                {
                    Id = LlmProviderId.NewId(),
                    Name = DefaultName,
                    BaseUrl = legacy.BaseUrl,
                    Model = legacy.Model,
                    ApiKey = legacy.ApiKey,
                    ModelsCached = legacy.ModelsCached ?? []
                };
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The old provider config {Path} is damaged; it is kept and not imported", _legacyFilePath);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "The old provider config {Path} could not be read; the next request tries again", _legacyFilePath);
            _fileText = Unread;
            _isUnreadable = true;
            return null;
        }
    }

    private ProviderList Replace(ProviderList list)
    {
        if (_isUnreadable)
        {
            throw new ProviderStoreException($"The provider list cannot be read, so nothing was saved. Repair or remove {_filePath}.");
        }

        var saved = list with { Revision = _providerList.Revision + 1 };
        Save(saved);
        _providerList = saved;
        return saved;
    }

    /// <summary>Written beside the file and then moved over it, so a crash cannot leave half a list behind.</summary>
    private void Save(ProviderList list)
    {
        var temp = $"{_filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            var text = JsonSerializer.Serialize(list, JsonOptions);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                // The file holds API keys.
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(temp, options))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, _filePath, overwrite: true);
            _fileText = text;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the provider list to {Path}", _filePath);
            DeleteTemp(temp);
            throw new ProviderStoreException("The provider list could not be saved. See the backend log for the reason.", ex);
        }
    }

    private void DeleteTemp(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to remove the temporary file {Path}", temp);
        }
    }

    /// <summary>Null when there is no file. Another process may replace the file while it is read.</summary>
    private string? ReadText()
    {
        try
        {
            using var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            _logger.LogTrace("There is no provider list yet ({Reason})", ex.GetType().Name);
            return null;
        }
    }

    private sealed record LegacyDocument(
        string? BaseUrl,
        string? Model,
        string? ApiKey,
        List<string>? ModelsCached);
}
