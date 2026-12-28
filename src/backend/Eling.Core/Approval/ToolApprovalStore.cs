using System.Text.Json;

using Eling.Core.Database;
using Eling.Core.Serialization;

namespace Eling.Core.Approval;

/// <summary>
/// The shared approval queue as one JSON file in the central Eling
/// directory: waiting requests, their decisions, auto-allow grants and the
/// machine-wide wait limit.
///
/// <para>
/// Every operation takes one cross-process lock
/// (<see cref="CacheFileLock"/>, named from the directory), reads the whole
/// document, changes what it must, and replaces the file atomically (a temp
/// file plus a move) - the commit-lease store's pattern. A reader therefore
/// never sees a half-written document, and two processes filing at once lose
/// nothing.
/// </para>
/// <para>
/// A file that is not valid JSON is reported (an
/// <see cref="InvalidDataException"/> naming the path), never silently
/// replaced: a corrupt queue may still hold a person's pending decision.
/// </para>
/// </summary>
public sealed class ToolApprovalStore : IToolApprovalStore
{
    /// <summary>
    /// How long a waiting request may go without a heartbeat before it counts
    /// as abandoned. <see cref="Decide"/> expires a stale request instead of
    /// deciding it: the caller that filed it is gone, so it can never be
    /// approved. At exactly this age the heartbeat is stale.
    /// </summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(15);

    /// <summary>Finished requests are kept this long after they finished, then removed.</summary>
    private static readonly TimeSpan FinishedRetention = TimeSpan.FromHours(24);

    private const string StoreFileName = "db-approvals.json";

    /// <summary>
    /// The lock's purpose. The directory may hold other stores, and each one
    /// must have its own lock, so the name is scoped by purpose as well.
    /// </summary>
    private const string LockPurpose = "db-approvals";

    private const string TempSuffix = ".tmp";

    private readonly string _filePath;
    private readonly CacheFileLock _lock;
    private readonly TimeProvider _timeProvider;

    /// <param name="directory">The central Eling directory the shared file lives in.</param>
    /// <param name="timeProvider">The clock behind staleness, decisions and retention.</param>
    public ToolApprovalStore(string directory, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var root = Path.GetFullPath(directory);
        _filePath = Path.Combine(root, StoreFileName);
        _lock = new CacheFileLock(CacheFileLock.NameFor(root, LockPurpose));
        _timeProvider = timeProvider;
    }

    /// <summary>The shared file this store reads and writes.</summary>
    public string FilePath => _filePath;

    public ToolApprovalRequest Create(ToolApprovalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        Update(document =>
        {
            // Opportunistic, under the same lock as the write: the queue
            // self-cleans whenever a request is filed, so it never grows
            // without a sweeper.
            var now = _timeProvider.GetUtcNow();
            PruneFinishedLocked(document, now);
            PruneExpiredGrantsLocked(document, now);
            document.Requests.RemoveAll(r => string.Equals(r.Id, request.Id, StringComparison.Ordinal));
            document.Requests.Add(request);
            return true;
        });

        return request;
    }

    public ToolApprovalRequest? Find(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return Read(document => document.Requests
            .FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal)));
    }

    public IReadOnlyList<ToolApprovalRequest> Pending()
        => Read(document => (IReadOnlyList<ToolApprovalRequest>)document.Requests
            .Where(r => r.Status == ToolApprovalStatus.Pending)
            .OrderBy(r => r.CreatedAt)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList());

    public void Heartbeat(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        Update(document =>
        {
            var index = IndexOf(document, id);
            if (index < 0 || !IsWaiting(document.Requests[index].Status)) return false;
            document.Requests[index] = document.Requests[index] with { HeartbeatAt = _timeProvider.GetUtcNow() };
            return true;
        });
    }

    public bool Decide(string id, bool approve, string? approval)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        var decided = false;
        Update(document =>
        {
            var index = IndexOf(document, id);
            if (index < 0) return false;

            var request = document.Requests[index];
            if (request.Status != ToolApprovalStatus.Pending) return false;

            var now = _timeProvider.GetUtcNow();
            if (now - request.HeartbeatAt >= StaleAfter)
            {
                // The caller stopped heartbeating: expire rather than approve,
                // so a dead caller's request can never run.
                document.Requests[index] = request with
                {
                    Status = ToolApprovalStatus.Expired,
                    DecidedAt = now,
                };
                return true;
            }

            document.Requests[index] = request with
            {
                Status = approve ? ToolApprovalStatus.Approved : ToolApprovalStatus.Denied,
                DecidedAt = now,
                Approval = approve ? approval : null,
            };
            decided = true;
            return true;
        });

        return decided;
    }

    public bool Claim(string id, string? requesterId = null)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;

        var claimed = false;
        Update(document =>
        {
            var index = IndexOf(document, id);
            if (index < 0 || document.Requests[index].Status != ToolApprovalStatus.Approved) return false;

            // Only the process that filed the request may claim it. A request
            // written before the field existed has no identity to compare,
            // so it keeps the old behaviour.
            var stored = document.Requests[index].RequesterId;
            if (!string.IsNullOrEmpty(stored) && !string.Equals(stored, requesterId, StringComparison.Ordinal))
                return false;

            // Approved -> executing happens once; a second claim finds
            // executing and is refused.
            document.Requests[index] = document.Requests[index] with { Status = ToolApprovalStatus.Executing };
            claimed = true;
            return true;
        });

        return claimed;
    }

    public void Complete(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        Update(document =>
        {
            var index = IndexOf(document, id);
            if (index < 0 || document.Requests[index].Status != ToolApprovalStatus.Executing) return false;
            document.Requests[index] = document.Requests[index] with { Status = ToolApprovalStatus.Done };
            return true;
        });
    }

    public void Expire(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        Update(document =>
        {
            var index = IndexOf(document, id);
            if (index < 0) return false;

            var request = document.Requests[index];
            if (!IsWaiting(request.Status)) return false;

            // A decided-but-unclaimed request keeps its approval timestamp;
            // one that never had a decision records when it expired.
            document.Requests[index] = request with
            {
                Status = ToolApprovalStatus.Expired,
                DecidedAt = request.DecidedAt ?? _timeProvider.GetUtcNow(),
            };
            return true;
        });
    }

    public IReadOnlyList<ToolApprovalGrant> GrantsFor(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return [];

        return Read(document =>
        {
            var now = _timeProvider.GetUtcNow();
            return (IReadOnlyList<ToolApprovalGrant>)document.Grants
                .Where(g => string.Equals(g.ConnectionId, connectionId, StringComparison.Ordinal) && now < g.ExpiresAt)
                .OrderBy(g => g.CreatedAt)
                .ToList();
        });
    }

    public ToolApprovalGrant SaveGrant(ToolApprovalGrant grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        var stored = grant;
        Update(document =>
        {
            var now = _timeProvider.GetUtcNow();
            var pruned = PruneExpiredGrantsLocked(document, now);

            // An expired grant, or one that names nothing, is not stored.
            if (now >= grant.ExpiresAt || grant.Operations is not { Count: > 0 }) return pruned;

            // Replaced only by a grant on the same connection that names exactly
            // the same operations; every other grant of the connection stays as it is.
            var named = grant.Operations.ToHashSet(StringComparer.Ordinal);
            document.Grants.RemoveAll(g =>
                string.Equals(g.ConnectionId, grant.ConnectionId, StringComparison.Ordinal)
                && SameOperations(g.Operations, named));

            // A row is identified by its connection and CreatedAt, so the new row
            // takes an instant no other row of that connection holds.
            stored = grant;
            while (document.Grants.Any(g =>
                string.Equals(g.ConnectionId, stored.ConnectionId, StringComparison.Ordinal)
                && g.CreatedAt.UtcTicks == stored.CreatedAt.UtcTicks))
            {
                stored = stored with { CreatedAt = stored.CreatedAt.AddTicks(1) };
            }

            document.Grants.Add(stored);
            return true;
        });

        return stored;
    }

    /// <summary>Whether a stored grant names exactly the given operations, in any order.</summary>
    private static bool SameOperations(IReadOnlyList<string>? operations, HashSet<string> named)
        => operations is not null && new HashSet<string>(operations, StringComparer.Ordinal).SetEquals(named);

    public bool RevokeGrant(string connectionId)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return false;

        var revoked = false;
        Update(document =>
        {
            revoked = document.Grants
                .RemoveAll(g => string.Equals(g.ConnectionId, connectionId, StringComparison.Ordinal)) > 0;
            return revoked;
        });

        return revoked;
    }

    public bool RevokeGrant(string connectionId, DateTimeOffset createdAt)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return false;

        var revoked = false;
        Update(document =>
        {
            // Ticks, not the offset value: a round trip through JSON keeps the instant only.
            revoked = document.Grants.RemoveAll(g =>
                string.Equals(g.ConnectionId, connectionId, StringComparison.Ordinal)
                && g.CreatedAt.UtcTicks == createdAt.UtcTicks) > 0;
            return revoked;
        });

        return revoked;
    }

    public ToolApprovalSettings Settings()
        => Read(document => document.Settings ?? new ToolApprovalSettings(ToolApprovalSettings.Default));

    public void SaveSettings(ToolApprovalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Update(document =>
        {
            document.Settings = settings;
            return true;
        });
    }

    public void Cleanup(DateTimeOffset now)
        => Update(document =>
        {
            // Both prunes run: a short-circuit would skip the grants once requests changed.
            var requests = PruneFinishedLocked(document, now);
            var grants = PruneExpiredGrantsLocked(document, now);
            return requests || grants;
        });

    /// <summary>Removes grants that have expired; an expired grant covers nothing. True when one was removed.</summary>
    private static bool PruneExpiredGrantsLocked(ToolApprovalDocument document, DateTimeOffset now)
        => document.Grants.RemoveAll(g => now >= g.ExpiresAt) > 0;

    /// <summary>
    /// Removes requests that can no longer change and are past the retention
    /// window. Returns true when something was removed, so the caller only
    /// rewrites the file on a real change.
    ///
    /// <para>
    /// "Finished" is wider than the terminal states: an <c>executing</c>
    /// request has left the waiting states and nothing will ever move it again
    /// (the pipeline that claimed it has no way back to complete it), and a
    /// pending or approved request whose heartbeat went stale can never be
    /// approved (<see cref="Decide"/> expires it instead). Keeping those
    /// forever let the shared file grow without bound while every operation
    /// reads, parses and rewrites it. Each is kept for the retention window
    /// after its last activity, then removed.
    /// </para>
    /// </summary>
    private static bool PruneFinishedLocked(ToolApprovalDocument document, DateTimeOffset now)
    {
        var cutoff = now - FinishedRetention;
        return document.Requests.RemoveAll(r => IsPrunable(r, now, cutoff)) > 0;
    }

    private static bool IsPrunable(ToolApprovalRequest request, DateTimeOffset now, DateTimeOffset cutoff)
    {
        // Terminal (done/denied/expired) or executing: nothing can move it
        // again, so it goes one retention window after it finished.
        if (IsFinished(request.Status) || request.Status == ToolApprovalStatus.Executing)
        {
            return FinishedAt(request) < cutoff;
        }

        // Still waiting only in name: a stale heartbeat can never be approved.
        return IsWaiting(request.Status)
            && now - request.HeartbeatAt >= StaleAfter
            && request.HeartbeatAt < cutoff;
    }

    private static DateTimeOffset FinishedAt(ToolApprovalRequest request)
        => request.DecidedAt ?? request.CreatedAt;

    private static bool IsFinished(string status)
        => status is ToolApprovalStatus.Done or ToolApprovalStatus.Denied or ToolApprovalStatus.Expired;

    /// <summary>Waiting = still owned by a live requester; only these may heartbeat or expire.</summary>
    private static bool IsWaiting(string status)
        => status is ToolApprovalStatus.Pending or ToolApprovalStatus.Approved;

    private static int IndexOf(ToolApprovalDocument document, string id)
        => document.Requests.FindIndex(r => string.Equals(r.Id, id, StringComparison.Ordinal));

    /// <summary>A whole-file read under the lock; takes no write.</summary>
    private T Read<T>(Func<ToolApprovalDocument, T> read) => _lock.Run(() => read(LoadCore()));

    /// <summary>
    /// One read-modify-write under the lock: <paramref name="change"/> mutates
    /// the document and says whether it changed anything; only then is the
    /// file replaced.
    /// </summary>
    private void Update(Func<ToolApprovalDocument, bool> change)
    {
        _lock.Run(() =>
        {
            var document = LoadCore();
            if (change(document)) SaveCore(document);
        });
    }

    /// <summary>
    /// Reads the document. A missing or empty file is an empty document; a
    /// corrupt one is reported with its path (never swallowed, never treated
    /// as empty, so a later write cannot destroy a person's pending queue).
    /// </summary>
    private ToolApprovalDocument LoadCore()
    {
        if (!File.Exists(_filePath)) return new ToolApprovalDocument();

        var json = File.ReadAllText(_filePath);
        if (string.IsNullOrWhiteSpace(json)) return new ToolApprovalDocument();

        ToolApprovalDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<ToolApprovalDocument>(json, JsonDefaults.Shared);
        }
        catch (JsonException ex)
        {
            // Reported, not swallowed: the caller must know the file is
            // corrupt, and the message names the file a person has to fix.
            throw new InvalidDataException(
                $"The tool-approval store at '{_filePath}' is not valid JSON. Fix or remove the file, then retry.",
                ex);
        }

        document ??= new ToolApprovalDocument();

        // A hand-edited file may carry nulls where a section is missing.
        document.Requests ??= [];
        document.Grants ??= [];
        document.Settings ??= new ToolApprovalSettings(ToolApprovalSettings.Default);
        return document;
    }

    /// <summary>
    /// Replaces the file atomically: the whole document goes to a temp file
    /// first, then one move puts it in place, so a reader (and a crash) never
    /// sees half a document. Runs under the lock, so the temp name cannot be
    /// contended.
    /// </summary>
    private void SaveCore(ToolApprovalDocument document)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var tempPath = _filePath + TempSuffix;
        File.WriteAllText(tempPath, JsonSerializer.Serialize(document, JsonDefaults.Shared));
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
