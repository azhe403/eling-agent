using Eling.Core.Notifications;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Database;

/// <summary>
/// The feed notice for a RabbitMQ write that ran under a temporary auto-allow
/// grant, so the dashboard and web push show it after the fact. Info level and
/// not actionable. It names the connection, vhost, target and outcome only,
/// never the payload or credentials. Best-effort: a failed notice is logged and
/// never fails the write it describes.
/// </summary>
public static class RabbitMqWriteNotice
{
    /// <summary>The notice kind the feed filters on.</summary>
    public const string Kind = "rabbitmq_write";

    public static async Task PublishAsync(
        INotificationPublisher? notifications,
        ILogger? logger,
        string operation,
        string connectionName,
        string vhost,
        string target,
        string outcome,
        CancellationToken ct)
    {
        if (notifications is null) return;
        try
        {
            await notifications.PublishAsync(new NotificationDraft(
                Kind,
                NotificationLevel.Info,
                $"{operation} ran under an auto-allow grant",
                $"{connectionName} · vhost {vhost} · {target}: {outcome}.",
                "rabbitmq"), ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not record the notice for an auto-allowed {Operation}; the write itself is done.", operation);
        }
    }
}
