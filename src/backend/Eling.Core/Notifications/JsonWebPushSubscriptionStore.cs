using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Core.Notifications;

/// <summary>
/// JSON-backed browser push subscription registry, mirroring
/// <c>JsonNotificationStore</c>: a cross-process mutex guards an atomic
/// <c>.tmp</c> write, and unreadable data is swallowed (logged) in favour of an
/// empty registry. The endpoint is the identity - a browser re-subscribing with
/// fresh keys updates its row instead of adding a duplicate - and the original
/// creation time survives that refresh.
/// </summary>
public sealed class JsonWebPushSubscriptionStore : IWebPushSubscriptionStore
{
    private const string MutexName = @"Global\eling-web-push-subscriptions";
    private const string TempSuffix = ".tmp";
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);
    private static readonly Mutex Gate = new(initiallyOwned: false, MutexName);

    private readonly string _filePath;
    private readonly ILogger<JsonWebPushSubscriptionStore>? _logger;

    public JsonWebPushSubscriptionStore(
        string filePath,
        ILogger<JsonWebPushSubscriptionStore>? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _logger = logger;
    }

    public Task<IReadOnlyList<WebPushSubscription>> ListAsync(CancellationToken ct = default)
    {
        var subscriptions = WithGate(() => LoadCore()
            .OrderByDescending(s => s.CreatedAt)
            .ThenBy(s => s.Endpoint, StringComparer.Ordinal)
            .ToList());
        return Task.FromResult<IReadOnlyList<WebPushSubscription>>(subscriptions);
    }

    public Task UpsertAsync(WebPushSubscription subscription, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(subscription);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription.Endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription.P256dh);
        ArgumentException.ThrowIfNullOrWhiteSpace(subscription.Auth);

        WithGate(() =>
        {
            var subscriptions = LoadCore();
            var index = subscriptions.FindIndex(s =>
                string.Equals(s.Endpoint, subscription.Endpoint, StringComparison.Ordinal));
            if (index >= 0)
            {
                // Same browser: refresh the keys and label, keep the first-seen time.
                subscriptions[index] = subscription with { CreatedAt = subscriptions[index].CreatedAt };
            }
            else
            {
                subscriptions.Add(subscription);
            }

            SaveCore(subscriptions);
            return true;
        });
        return Task.CompletedTask;
    }

    public Task<bool> RemoveAsync(string endpoint, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return Task.FromResult(false);

        var removed = WithGate(() =>
        {
            var subscriptions = LoadCore();
            var count = subscriptions.RemoveAll(s =>
                string.Equals(s.Endpoint, endpoint, StringComparison.Ordinal));
            if (count > 0) SaveCore(subscriptions);
            return count > 0;
        });
        return Task.FromResult(removed);
    }

    public Task<int> RemoveManyAsync(IReadOnlyCollection<string> endpoints, CancellationToken ct = default)
    {
        if (endpoints is null || endpoints.Count == 0) return Task.FromResult(0);
        var wanted = new HashSet<string>(endpoints, StringComparer.Ordinal);

        var removed = WithGate(() =>
        {
            var subscriptions = LoadCore();
            var count = subscriptions.RemoveAll(s => wanted.Contains(s.Endpoint));
            if (count > 0) SaveCore(subscriptions);
            return count;
        });
        return Task.FromResult(removed);
    }

    private List<WebPushSubscription> LoadCore()
    {
        if (!File.Exists(_filePath)) return [];
        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<List<WebPushSubscription>>(json, JsonDefaults.Shared) ?? [];
        }
        catch (JsonException ex)
        {
            _logger?.LogWarning(ex, "Ignoring unreadable web push subscription store at {Path}.", _filePath);
            return [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger?.LogWarning(ex, "Could not read the web push subscription store at {Path}; starting empty.", _filePath);
            return [];
        }
    }

    private void SaveCore(List<WebPushSubscription> subscriptions)
    {
        var dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = _filePath + TempSuffix;
        File.WriteAllText(tempPath, JsonSerializer.Serialize(subscriptions, JsonDefaults.Shared));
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
                    $"Timed out after {GateTimeout} waiting for the web push subscription store gate.");
            }
        }
        catch (AbandonedMutexException ex)
        {
            _logger?.LogWarning(ex, "Acquired the web push subscription store gate after it was abandoned; continuing.");
        }
    }
}
