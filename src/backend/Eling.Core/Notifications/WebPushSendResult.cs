namespace Eling.Core.Notifications;

/// <summary>Outcome of one push fan-out: delivered, failed (kept for retry) and pruned (gone) subscriptions.</summary>
public sealed record WebPushSendResult(
    int Sent,
    int Failed,
    int Removed);
