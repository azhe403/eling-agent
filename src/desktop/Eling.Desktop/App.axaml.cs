using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Eling.Desktop.Services;
using Eling.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop;

public partial class App : Application
{
    private readonly IServiceProvider? _services;
    private TrayIcon? _trayIcon;

    public App() : this(null) { }

    public IServiceProvider? Services => _services;

    public App(IServiceProvider? services)
    {
        _services = services;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && _services != null)
        {
            // Before the window opens, so the dock knows it from the start.
            RegisterWithLinuxDesktop(_services.GetRequiredService<ILogger<LinuxDesktopEntry>>());
            var window = _services.GetRequiredService<MainWindow>();
            desktop.MainWindow = window;
            SetupTrayIcon(desktop, window);
            _services.GetRequiredService<INativeToastService>().Clicked += () => Dispatcher.UIThread.Post(() => ShowWindow(window));
            desktop.Exit += (_, _) => _trayIcon?.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void RegisterWithLinuxDesktop(ILogger logger)
    {
        if (!OperatingSystem.IsLinux() || Environment.ProcessPath is not { } program) return;
        // Started as "dotnet eling-desktop.dll", the program alone would not be enough.
        var assembly = Environment.GetCommandLineArgs()[0];
        string[] command = Path.GetFileNameWithoutExtension(program) == "dotnet" ? [program, Path.GetFullPath(assembly)] : [program];
        new LinuxDesktopEntry(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), logger)
            .Register(command, Environment.GetEnvironmentVariable, () => AssetLoader.Open(new Uri("avares://eling-desktop/Assets/eling-logo.png")));
    }

    /// <summary>
    /// The tray icon is the way back once the window is hidden by close-to-tray:
    /// Show reopens it, Exit is the only real quit path from there.
    /// </summary>
    private void SetupTrayIcon(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window)
    {
        try
        {
            var show = new NativeMenuItem("Show Eling");
            show.Click += (_, _) => ShowWindow(window);

            var exit = new NativeMenuItem("Exit");
            exit.Click += (_, _) =>
            {
                window.ForceClose = true;
                desktop.Shutdown();
            };

            var menu = new NativeMenu();
            menu.Items.Add(show);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exit);

            var settings = _services?.GetService<DesktopSettingsStore>();
            _trayIcon = new TrayIcon
            {
                Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://eling-desktop/Assets/eling.ico"))),
                ToolTipText = "Eling",
                Menu = menu,
                // Only shown when close-to-tray is on: a user who wants a plain
                // window-close app should not get a tray icon they never asked for.
                IsVisible = settings?.GetCloseToTray() == true
            };
            _trayIcon.Clicked += (_, _) => ShowWindow(window);
            TrayIcon.SetIcons(this, new TrayIcons { _trayIcon });

            if (settings is not null)
            {
                var tray = _trayIcon;
                settings.CloseToTrayChanged += enabled =>
                {
                    if (!enabled)
                    {
                        // Un-hide first: with the icon gone, a hidden window would be unreachable.
                        ShowWindow(window);
                    }

                    tray.IsVisible = enabled;
                };
            }
        }
        catch (Exception ex)
        {
            // A missing tray must never stop the app from starting.
            _services?
                .GetService<ILoggerFactory>()?
                .CreateLogger<App>()
                .LogWarning(ex, "Tray icon could not be created");
        }
    }

    private static void ShowWindow(MainWindow window)
    {
        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }
}
