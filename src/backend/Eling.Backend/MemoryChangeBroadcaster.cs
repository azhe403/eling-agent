using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using Eling.Core;
using Eling.Core.Memory;
using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace Eling.Backend;

public sealed class MemoryChangeBroadcaster : IMemoryChangeNotifier
{
    private readonly object _lock = new();
    private readonly List<Channel<string>> _subscribers = [];
    private readonly INotificationPublisher? _notificationPublisher;
    private readonly ILogger<MemoryChangeBroadcaster>? _logger;

    public MemoryChangeBroadcaster(
        INotificationPublisher? notifications = null,
        ILogger<MemoryChangeBroadcaster>? logger = null)
    {
        _notificationPublisher = notifications;
        _logger = logger;
    }

    public void Notify(string reason = "mutation")
    {
        Publish(reason);
        PublishActivity(reason);
    }

    /// <summary>
    /// Publishes a scoped change as one compact JSON frame. The topic stays the
    /// shared one; workspace_id (and its root) travel in the payload so a
    /// dashboard filtered to one workspace can ignore events from the others.
    /// </summary>
    public void Notify(string reason, string workspaceId, string workspaceRoot)
    {
        Publish(JsonSerializer.Serialize(new
        {
            topic = reason,
            workspace_id = workspaceId,
            workspace = workspaceRoot,
        }));
        PublishActivity(reason);
    }

    /// <summary>
    /// Fans every topic out as a feed entry too. Best-effort and off the SSE
    /// path: a broken notification store must never delay or break a broadcast.
    /// </summary>
    private void PublishActivity(string topic)
    {
        if (_notificationPublisher is null) return;
        _ = PublishActivityAsync(topic);
    }

    private async Task PublishActivityAsync(string topic)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            // Born read: activity is informational and must never inflate the
            // needs-attention badge.
            await _notificationPublisher!.PublishAsync(new NotificationDraft(
                "activity_" + SanitizeKind(topic),
                NotificationLevel.Info,
                NotificationTopicTitles.TitleFor(topic),
                $"The '{topic}' stream reported a change.",
                "topic:" + topic,
                CreatedAt: now,
                ReadAt: now));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Activity notification for topic {Topic} failed; the SSE broadcast already went out.", topic);
        }
    }

    /// <summary>Topic names carry ':' and '-'; kinds stay lowercase snake_case.</summary>
    private static string SanitizeKind(string topic) =>
        string.Concat(topic.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_'));

    private void Publish(string payload)
    {
        lock (_lock)
        {
            foreach (var sub in _subscribers)
            {
                sub.Writer.TryWrite(payload);
            }
        }
    }

    public Task NotifyAsync(string reason = "mutation", CancellationToken cancellationToken = default)
    {
        Notify(reason);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<string> SubscribeAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        lock (_lock)
        {
            _subscribers.Add(channel);
        }

        try
        {
            while (await channel.Reader.WaitToReadAsync(cancellationToken))
            {
                while (channel.Reader.TryRead(out var item))
                {
                    yield return item;
                }
            }
        }
        finally
        {
            lock (_lock)
            {
                _subscribers.Remove(channel);
            }
            channel.Writer.TryComplete();
        }
    }
}
