using System.Text.Json;
using Eling.Core.Scope;

namespace Eling.Backend.Apiker;

/// <summary>
/// Persists the Apiker tree position at &lt;data-root&gt;/apiker/tree-state.json.
/// A change is a read-modify-write under a cross-process lock, so two hosts
/// clicking at once keep each other's nodes. A missing or unreadable file reads
/// as the default position.
/// </summary>
public sealed class ApikerTreeStateStore
{
    public const string CollapsedModules = "collapsedModules";
    public const string OpenFolders = "openFolders";
    public const string OpenScratchFolders = "openScratchFolders";
    public const string ScratchCollapsed = "scratchCollapsed";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly string _lockPath;
    private readonly ILogger<ApikerTreeStateStore> _logger;

    public ApikerTreeStateStore(UserScope userScope, ILogger<ApikerTreeStateStore> logger)
    {
        ArgumentNullException.ThrowIfNull(userScope);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        Directory.CreateDirectory(userScope.ApikerDirectory);
        _filePath = Path.Combine(userScope.ApikerDirectory, "tree-state.json");
        _lockPath = _filePath + ".lock";
    }

    /// <summary>Returns an error message when the change is not valid, otherwise null.</summary>
    public static string? Validate(ApikerTreeStateChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (change.Section is not (CollapsedModules or OpenFolders or OpenScratchFolders or ScratchCollapsed))
            return $"section must be {CollapsedModules}, {OpenFolders}, {OpenScratchFolders} or {ScratchCollapsed}";
        if (change.Section != ScratchCollapsed && string.IsNullOrWhiteSpace(change.Key))
            return "key is required";
        return null;
    }

    public ApikerTreeState Read() => ReadFile();

    /// <summary>Changes whenever the file does, whichever process wrote it.</summary>
    public string ChangeToken()
    {
        var info = new FileInfo(_filePath);
        return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "";
    }

    public ApikerTreeState Change(ApikerTreeStateChange change)
    {
        var error = Validate(change);
        if (error is not null) throw new ArgumentException(error, nameof(change));
        lock (_gate)
        {
            using var gate = Acquire();
            var next = Apply(ReadFile(), change);
            Write(next);
            return next;
        }
    }

    private static ApikerTreeState Apply(ApikerTreeState state, ApikerTreeStateChange change) => change.Section switch
    {
        ScratchCollapsed => state with { ScratchCollapsed = !change.Open },
        CollapsedModules => state with { CollapsedModules = SetMember(state.CollapsedModules, change.Key!, !change.Open) },
        OpenFolders => state with { OpenFolders = SetMember(state.OpenFolders, change.Key!, change.Open) },
        _ => state with { OpenScratchFolders = SetMember(state.OpenScratchFolders, change.Key!, change.Open) },
    };

    private static IReadOnlyList<string> SetMember(IReadOnlyList<string> keys, string key, bool member)
    {
        var rest = keys.Where(k => k != key).ToList();
        if (member) rest.Add(key);
        return rest;
    }

    private FileStream Acquire()
    {
        var giveUpAt = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            try
            {
                return new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < giveUpAt)
            {
                Thread.Sleep(15);
            }
        }
    }

    private ApikerTreeState ReadFile()
    {
        if (!File.Exists(_filePath)) return new ApikerTreeState();
        try
        {
            return JsonSerializer.Deserialize<ApikerTreeState>(File.ReadAllText(_filePath), Json) ?? new ApikerTreeState();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not read Apiker tree state at {Path}; using the default position", _filePath);
            return new ApikerTreeState();
        }
    }

    private void Write(ApikerTreeState state)
    {
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
        File.Move(temp, _filePath, overwrite: true);
    }
}
