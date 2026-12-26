using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>Notifications through the service of the Linux desktop. Supported once that service has answered.</summary>
public sealed class LinuxNotificationService : INativeToastService, IDisposable
{
    /// <summary>The key a service uses for a click on the notification itself.</summary>
    private const string ClickAction = "default";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly INotificationBus _bus;
    private readonly ILogger<LinuxNotificationService> _logger;
    private readonly HashSet<uint> _shown = [];
    private IReadOnlyList<string>? _capabilities;

    public LinuxNotificationService(INotificationBus bus, ILogger<LinuxNotificationService> logger)
    {
        _bus = bus;
        _logger = logger;
        _bus.ActionInvoked += OnActionInvoked;
    }

    public bool IsSupported => _capabilities is not null;

    public event Action? Clicked;

    public async Task CheckAsync()
    {
        try
        {
            // Connecting must not run on the caller's thread, which draws the window.
            _capabilities = await Task.Run(_bus.GetCapabilitiesAsync).WaitAsync(Timeout);
        }
        catch (Exception ex)
        {
            _capabilities = null;
            _logger.LogInformation(ex, "No notification service answered on the session bus");
        }
    }

    public async Task<string?> ShowAsync(string title, string message)
    {
        if (_capabilities is null) await CheckAsync();
        if (_capabilities is not { } capabilities) return "No notification service answered on this desktop.";
        var body = SystemNotifications.Clean(message, SystemNotifications.MaxMessage);
        if (capabilities.Contains("body-markup")) body = body.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        string[] actions = capabilities.Contains("actions") ? [ClickAction, "Open Eling"] : [];
        try
        {
            var id = await Task.Run(() => _bus.NotifyAsync(SystemNotifications.Clean(title, SystemNotifications.MaxTitle), body, actions)).WaitAsync(Timeout);
            lock (_shown)
            {
                _shown.Add(id);
            }

            return null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Showing a notification failed");
            return ex is TimeoutException ? "The notification service did not answer." : $"The notification service refused it: {ex.Message}";
        }
    }

    /// <summary>Every program hears every click, so only the notifications of this one count.</summary>
    private void OnActionInvoked(uint id, string action)
    {
        lock (_shown)
        {
            if (action != ClickAction || !_shown.Remove(id)) return;
        }

        Clicked?.Invoke();
    }

    public void Dispose()
    {
        _bus.ActionInvoked -= OnActionInvoked;
        (_bus as IDisposable)?.Dispose();
    }
}
