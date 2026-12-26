using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>Notifications through osascript. A click cannot be followed there.</summary>
public sealed class MacNotificationService(
    ILogger<MacNotificationService> logger,
    Func<Command, CancellationToken, Task<int>>? run = null) : INativeToastService
{
    private const string Program = "/usr/bin/osascript";

    /// <summary>Text reaches the script as arguments only. The first one is fixed: osascript stops looking for options there.</summary>
    private static readonly string[] Script =
    [
        "-e", "on run argv",
        "-e", "display notification (item 3 of argv) with title (item 2 of argv)",
        "-e", "end run",
        "eling"
    ];

    public bool IsSupported => run is not null || File.Exists(Program);

    public event Action? Clicked
    {
        add { }
        remove { }
    }

    public Task CheckAsync() => Task.CompletedTask;

    public async Task<string?> ShowAsync(string title, string message)
    {
        var errors = new StringBuilder();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var command = Cli.Wrap(Program)
                .WithArguments([.. Script, SystemNotifications.Clean(title, SystemNotifications.MaxTitle), SystemNotifications.Clean(message, SystemNotifications.MaxMessage)])
                .WithStandardErrorPipe(PipeTarget.ToStringBuilder(errors))
                .WithValidation(CommandResultValidation.None);
            var exitCode = run is null ? (await command.ExecuteAsync(timeout.Token)).ExitCode : await run(command, timeout.Token);
            if (exitCode == 0) return null;
            logger.LogWarning("osascript could not show a notification, exit code {ExitCode}: {Errors}", exitCode, errors.ToString().Trim());
            return $"The system refused the notification (exit code {exitCode}).";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Showing a notification failed");
            return "The notification could not be sent to the system.";
        }
    }
}
