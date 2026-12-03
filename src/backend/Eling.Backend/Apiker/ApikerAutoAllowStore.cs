using System.Collections.Concurrent;
using System.Text.Json;

namespace Eling.Backend.Apiker;

/// <summary>
/// Temporary "let it through" windows per module, kept beside the approval queue
/// so every process sees the same ones. A window ends by itself.
/// </summary>
public sealed class ApikerAutoAllowStore
{
    public static readonly TimeSpan MaxWindow = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, ApikerAutoAllowStore> Shared = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _filePath;
    private readonly string _lockPath;

    public ApikerAutoAllowStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, "auto-allow.json");
        _lockPath = _filePath + ".lock";
    }

    public static ApikerAutoAllowStore For(string directory) =>
        Shared.GetOrAdd(Path.GetFullPath(directory), path => new ApikerAutoAllowStore(path));

    /// <summary>Opens or extends the window for a module; returns when it ends.</summary>
    public DateTimeOffset Grant(string moduleId, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero || duration > MaxWindow) throw new ArgumentOutOfRangeException(nameof(duration));
        var until = DateTimeOffset.UtcNow + duration;
        Mutate(list =>
        {
            list.RemoveAll(a => a.ModuleId == moduleId);
            list.Add(new ApikerAutoAllow(moduleId, until));
        });
        return until;
    }

    public void Revoke(string moduleId) => Mutate(list => list.RemoveAll(a => a.ModuleId == moduleId));

    public bool IsActive(string moduleId) => Active().Any(a => a.ModuleId == moduleId);

    public IReadOnlyList<ApikerAutoAllow> Active() => Mutate(_ => { });

    private List<ApikerAutoAllow> Mutate(Action<List<ApikerAutoAllow>> work)
    {
        using var gate = Acquire();
        var list = Read();
        var before = list.Count;
        list.RemoveAll(a => a.ExpiresAt <= DateTimeOffset.UtcNow);
        var expired = list.Count != before;
        var snapshot = list.Select(a => a).ToList();
        work(list);
        if (expired || !snapshot.SequenceEqual(list)) Write(list);
        return list;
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

    private List<ApikerAutoAllow> Read()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ApikerAutoAllow>>(File.ReadAllText(_filePath), Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private void Write(List<ApikerAutoAllow> list)
    {
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(list, Json));
        File.Move(temp, _filePath, overwrite: true);
    }
}