using System.Collections.Concurrent;
using System.Text.Json;

namespace Eling.Backend.Apiker;

/// <summary>
/// The approval queue, shared by every process on the machine through one file:
/// an agent's MCP host writes a request and the dashboard owner decides it.
/// Changes run under an exclusive lock file and are written by replacing the file.
/// </summary>
public sealed class ApikerApprovalStore
{
    private const string FileName = "approvals.json";
    private const int MaxBodyCharacters = 2000;

    /// <summary>A request nobody has refreshed for this long is no longer being waited for.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan KeepFinishedFor = TimeSpan.FromHours(1);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, ApikerApprovalStore> Shared = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _filePath;
    private readonly string _lockPath;

    public ApikerApprovalStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _filePath = Path.Combine(directory, FileName);
        _lockPath = _filePath + ".lock";
    }

    /// <summary>One store per directory, so the tool and the routes of a process see the same queue.</summary>
    public static ApikerApprovalStore For(string directory) =>
        Shared.GetOrAdd(Path.GetFullPath(directory), path => new ApikerApprovalStore(path));

    public ApikerApproval Create(
        string moduleId,
        string method,
        string url,
        string? body,
        string requestName,
        string reason,
        DateTimeOffset heartbeatAt)
    {
        var trimmed = body is { Length: > MaxBodyCharacters } ? body[..MaxBodyCharacters] + "…" : body;
        var request = new ApikerApproval(
            "apr-" + Guid.NewGuid().ToString("N")[..12], moduleId, method.ToUpperInvariant(), url, trimmed, requestName, reason.Trim(),
            ApikerApprovalStatus.Pending, DateTimeOffset.UtcNow, heartbeatAt, null);
        Mutate(list => { list.Add(request); return true; });
        return request;
    }

    /// <summary>Every entry, for the file's own history; callers mostly want <see cref="Pending"/>.</summary>
    public IReadOnlyList<ApikerApproval> All() => Mutate(_ => false);

    public ApikerApproval? Find(string id) => All().FirstOrDefault(a => a.Id == id);

    /// <summary>Requests an agent is still waiting on, oldest first.</summary>
    public IReadOnlyList<ApikerApproval> Pending() =>
        [.. All().Where(a => a.Status == ApikerApprovalStatus.Pending).OrderBy(a => a.CreatedAt)];

    /// <summary>Tells the waiting side that it is still there.</summary>
    public void Heartbeat(string id) => Update(id, a => a.Status == ApikerApprovalStatus.Pending, a => a with { HeartbeatAt = DateTimeOffset.UtcNow });

    /// <summary>Approves or denies a pending request. False when it is gone, decided or no longer awaited.</summary>
    public bool Decide(string id, bool approve) => Update(
        id,
        a => a.Status == ApikerApprovalStatus.Pending,
        a => a with
        {
            Status = approve ? ApikerApprovalStatus.Approved : ApikerApprovalStatus.Denied,
            DecidedAt = DateTimeOffset.UtcNow,
        });

    /// <summary>Takes an approved request for execution, once. False if it was not approved.</summary>
    public bool Claim(string id) => Update(
        id,
        a => a.Status == ApikerApprovalStatus.Approved,
        a => a with { Status = ApikerApprovalStatus.Executing });

    public void Expire(string id) => Update(
        id,
        a => a.Status == ApikerApprovalStatus.Pending,
        a => a with { Status = ApikerApprovalStatus.Expired, DecidedAt = DateTimeOffset.UtcNow });

    /// <summary>What a person sees of the queue: id and status per entry. Heartbeats are left out.</summary>
    public string Signature() => string.Join("|", All().Select(a => $"{a.Id}:{a.Status}"));

    /// <summary>Changes whenever the queue file does, whichever process wrote it.</summary>
    public string ChangeToken()
    {
        var info = new FileInfo(_filePath);
        return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "";
    }

    private bool Update(string id, Func<ApikerApproval, bool> applies, Func<ApikerApproval, ApikerApproval> change)
    {
        var done = false;
        Mutate(list =>
        {
            var at = list.FindIndex(a => a.Id == id);
            if (at < 0 || !applies(list[at])) return false;
            list[at] = change(list[at]);
            done = true;
            return true;
        });
        return done;
    }

    /// <summary>Reads the queue under the lock, lets <paramref name="work"/> change it, and writes it back if asked to.</summary>
    private List<ApikerApproval> Mutate(Func<List<ApikerApproval>, bool> work)
    {
        using var gate = Acquire();
        var list = Read();
        var changed = Tidy(list);
        changed |= work(list);
        if (changed) Write(list);
        return list;
    }

    // Expires requests nobody waits for and drops old finished ones.
    private static bool Tidy(List<ApikerApproval> list)
    {
        var now = DateTimeOffset.UtcNow;
        var changed = false;
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i].Status == ApikerApprovalStatus.Pending && now - list[i].HeartbeatAt > StaleAfter)
            {
                list[i] = list[i] with { Status = ApikerApprovalStatus.Expired, DecidedAt = now };
                changed = true;
            }
        }
        changed |= list.RemoveAll(a => a.Status != ApikerApprovalStatus.Pending && now - (a.DecidedAt ?? a.CreatedAt) > KeepFinishedFor) > 0;
        return changed;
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

    private List<ApikerApproval> Read()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<ApikerApproval>>(File.ReadAllText(_filePath), Json) ?? [];
        }
        catch (JsonException)
        {
            // A damaged queue only loses requests that were short-lived anyway.
            return [];
        }
    }

    private void Write(List<ApikerApproval> list)
    {
        var temp = _filePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(list, Json));
        File.Move(temp, _filePath, overwrite: true);
    }
}
