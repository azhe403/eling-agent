using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>The notification service of a Linux desktop, org.freedesktop.Notifications.</summary>
public interface INotificationBus
{
    /// <summary>The user used an action of a notification: its id and the action's key.</summary>
    event Action<uint, string>? ActionInvoked;

    Task<IReadOnlyList<string>> GetCapabilitiesAsync();

    /// <summary>Shows a notification and returns its id. Actions are pairs of key and label.</summary>
    Task<uint> NotifyAsync(string title, string body, string[] actions);
}
