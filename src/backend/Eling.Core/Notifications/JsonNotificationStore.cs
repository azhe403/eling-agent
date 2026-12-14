using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Notifications;

/// <summary>
/// JSON-backed notification feed, mirroring <c>JsonCommitLeaseStore</c>: a
/// cross-process mutex guards an atomic <c>.tmp</c> write, and unreadable data
/// is swallowed (logged) in favour of an empty feed. One file in the shared
/// central agent directory is read and written by every Eling process, so the
/// dashboard, MCP hosts and the scheduler all see the same entries.
///
/// <para>
/// The cap keeps the file bounded: the oldest READ entry goes first, and an
/// unread entry is never dropped while any read entry exists - a burst of
/// routine activity can therefore never push out an approval nobody answered.
/// Activity entries are born read, so they are the first to be evicted.
/// </para>
/// </summary>
public sealed class JsonNotificationStore : INotificationStore, INotificationPublisher
{
    /// <summary>How many entries the file keeps.</summary>
    public const int MaxEntries = 500;

    private const string MutexName = @"Global\eling-notifications";
    private const string TempSuffix = ".tmp";
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);
    private static readonly Mutex Gate = new(initiallyOwned: false, MutexName);

    private readonly string _filePath;
    private readonly TimeProvider _time;
    private readonly ILogger<JsonNotificationStore>? _logger;
    private readonly INotificationChangeNotifier? _notificationChangeNotifier;

    public JsonNotificationStore(
        string filePath,
        TimeProvider? time = null,
        ILogger<JsonNotificationStore>? logger = null,
        INotificationChangeNotifier? changeNotifier = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _time = time ?? TimeProvider.System;
        _logger = logger;
        _notificationChangeNotifier = changeNotifier;
    }

    public Task<NotificationSnapshot> ListAsync(int limit = 50, bool unreadOnly = false, CancellationToken ct = default)
    {
        var data = WithGate(LoadCore);
        return Task.FromResult(BuildSnapshot(data, limit, unreadOnly));
    }

    public async Task<ElingNotification> PublishAsync(NotificationDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var entry = WithGate(() =>
        {
            var data = LoadCore();
            var now = _time.GetUtcNow();
            var index = draft.DedupeKey is null
                ? -1
                : data.Entries.FindIndex(e => string.Equals(e.DedupeKey, draft.DedupeKey, StringComparison.Ordinal));

            ElingNotification saved;
            if (index >= 0)
            {
                // Upsert: the identity survives, so a client that saw the entry
                // before updates it instead of listing a duplicate; clearing
                // ReadAt re-raises a condition that came back.
                var existing = data.Entries[index];
                saved = existing with
                {
                    Kind = draft.Kind,
                    Level = draft.Level,
                    Title = draft.Title,
                    Message = draft.Message,
                    Source = draft.Source,
                    Workspace = draft.Workspace,
                    Link = draft.Link,
                    TargetId = draft.TargetId,
                    CreatedAt = draft.CreatedAt ?? now,
                    ReadAt = draft.ReadAt,
                };
                data.Entries[index] = saved;
            }
            else
            {
                saved = new ElingNotification(
                    System.Ulid.NewUlid().ToString().ToLowerInvariant(),
                    draft.Kind,
                    draft.Level,
                    draft.Title,
                    draft.Message,
                    draft.Source,
                    draft.Workspace,
                    draft.Link,
                    draft.TargetId,
                    draft.DedupeKey,
                    draft.CreatedAt ?? now,
                    draft.ReadAt);
                data.Entries.Add(saved);
            }

            EvictLocked(data);
            SaveCore(data);
            return saved;
        });

        await NotifyChangedAsync(ct);
        return entry;
    }

    public async Task<bool> MarkReadAsync(IReadOnlyCollection<string> ids, CancellationToken ct = default)
    {
        if (ids is null || ids.Count == 0) return false;
        var wanted = new HashSet<string>(ids, StringComparer.Ordinal);

        var changed = WithGate(() =>
        {
            var data = LoadCore();
            var now = _time.GetUtcNow();
            var changed = false;
            for (var i = 0; i < data.Entries.Count; i++)
            {
                var entry = data.Entries[i];
                if (entry.ReadAt is null && wanted.Contains(entry.Id))
                {
                    data.Entries[i] = entry with { ReadAt = now };
                    changed = true;
                }
            }

            if (changed) SaveCore(data);
            return changed;
        });

        if (changed) await NotifyChangedAsync(ct);
        return changed;
    }

    public async Task MarkAllReadAsync(CancellationToken ct = default)
    {
        var changed = WithGate(() =>
        {
            var data = LoadCore();
            var now = _time.GetUtcNow();
            var changed = false;
            for (var i = 0; i < data.Entries.Count; i++)
            {
                if (data.Entries[i].ReadAt is null)
                {
                    data.Entries[i] = data.Entries[i] with { ReadAt = now };
                    changed = true;
                }
            }

            if (changed) SaveCore(data);
            return changed;
        });

        if (changed) await NotifyChangedAsync(ct);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        WithGate(() =>
        {
            SaveCore(new NotificationStoreData());
            return true;
        });

        await NotifyChangedAsync(ct);
    }

    public async Task<bool> ResolveAsync(string targetId, string message, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return false;

        var resolved = WithGate(() =>
        {
            var data = LoadCore();
            var index = data.Entries.FindIndex(e =>
                string.Equals(e.TargetId, targetId, StringComparison.Ordinal));
            if (index < 0) return false;

            var entry = data.Entries[index];
            data.Entries[index] = entry with
            {
                Message = message,
                ReadAt = entry.ReadAt ?? _time.GetUtcNow(),
            };
            SaveCore(data);
            return true;
        });

        if (resolved) await NotifyChangedAsync(ct);
        return resolved;
    }

    Task INotificationPublisher.PublishAsync(NotificationDraft draft, CancellationToken ct)
        => PublishAsync(draft, ct);

    Task INotificationPublisher.ResolveAsync(string targetId, string message, CancellationToken ct)
        => ResolveAsync(targetId, message, ct);

    /// <summary>Best-effort wake of the SSE broadcaster; a failed wake never fails the mutation.</summary>
    private async Task NotifyChangedAsync(CancellationToken ct)
    {
        if (_notificationChangeNotifier is null) return;
        try
        {
            await _notificationChangeNotifier.NotifyAsync(ct);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Notification change notifier failed; the mutation itself landed.");
        }
    }

    private static NotificationSnapshot BuildSnapshot(NotificationStoreData data, int limit, bool unreadOnly)
    {
        var page = Math.Clamp(limit <= 0 ? 50 : limit, 1, MaxEntries);
        var ordered = data.Entries
            .OrderByDescending(e => e.CreatedAt)
            .ThenByDescending(e => e.Id, StringComparer.Ordinal)
            .Where(e => !unreadOnly || e.ReadAt is null)
            .Take(page)
            .ToList();
        return new NotificationSnapshot(ordered, data.Entries.Count(e => e.ReadAt is null));
    }

    /// <summary>Enforces the cap: oldest read first, oldest overall only when nothing is read.</summary>
    private static void EvictLocked(NotificationStoreData data)
    {
        while (data.Entries.Count > MaxEntries)
        {
            var victim = data.Entries
                .Where(e => e.ReadAt is not null)
                .OrderBy(e => e.CreatedAt)
                .ThenBy(e => e.Id, StringComparer.Ordinal)
                .FirstOrDefault()
                ?? data.Entries
                    .OrderBy(e => e.CreatedAt)
                    .ThenBy(e => e.Id, StringComparer.Ordinal)
                    .First();
            data.Entries.Remove(victim);
        }
    }

    /// <summary>Reads the file under the gate; an unreadable file becomes an empty feed, never an exception.</summary>
    private NotificationStoreData LoadCore()
    {
        if (!File.Exists(_filePath)) return new NotificationStoreData();
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<NotificationStoreData>(json, JsonDefaults.Shared)
                ?? new NotificationStoreData();
        }
        catch (JsonException ex)
        {
            _logger?.LogWarning(ex, "Ignoring unreadable notification store at {Path}.", _filePath);
            return new NotificationStoreData();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not read the notification store at {Path}; starting empty.", _filePath);
            return new NotificationStoreData();
        }
    }

    private void SaveCore(NotificationStoreData data)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _filePath + TempSuffix;
        File.WriteAllText(tempPath, JsonSerializer.Serialize(data, JsonDefaults.Shared));
        File.Move(tempPath, _filePath, overwrite: true);
    }

    private T WithGate<T>(Func<T> action)
    {
        EnterGate();
        try
        {
            return action();
        }
        finally
        {
            Gate.ReleaseMutex();
        }
    }

    private void EnterGate()
    {
        try
        {
            if (!Gate.WaitOne(GateTimeout))
            {
                throw new TimeoutException(
                    $"Timed out after {GateTimeout} waiting for the notification store gate.");
            }
        }
        catch (AbandonedMutexException ex)
        {
            _logger?.LogWarning(ex, "Acquired the notification store gate after it was abandoned; continuing.");
        }
    }

    private sealed class NotificationStoreData
    {
        public List<ElingNotification> Entries { get; set; } = [];
    }
}
