using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eling.Desktop;
using Eling.Desktop.Services;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel? _viewModel;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly ILogger<MainWindow>? _logger;
    private readonly DispatcherTimer _saveDebounceTimer;
    private bool _restoring;

    public MainWindow()
    {
        InitializeComponent();
        _saveDebounceTimer = CreateSaveTimer();
    }

    public MainWindow(MainViewModel viewModel, DesktopSettingsStore settingsStore, ILogger<MainWindow>? logger = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settingsStore = settingsStore;
        _logger = logger;
        DataContext = _viewModel;
        _saveDebounceTimer = CreateSaveTimer();

        if (Application.Current is App app && app.Services is not null)
        {
            this.FindControl<ChatView>("ChatPanel")?.DataContext =
                app.Services.GetRequiredService<ChatViewModel>();
            var foldersVm = app.Services.GetRequiredService<FoldersViewModel>();
            this.FindControl<FoldersView>("WorkspacesPanel")?.DataContext = foldersVm;
            var codebaseVm = app.Services.GetRequiredService<CodebaseViewModel>();
            this.FindControl<CodebaseView>("CodebasePanel")?.DataContext = codebaseVm;
            this.FindControl<SettingsView>("SettingsPanel")?.DataContext =
                app.Services.GetRequiredService<SettingsViewModel>();

            if (_viewModel is not null)
            {
                var vm = _viewModel;
                vm.OnWorkspaceRefreshRequested += () =>
                {
                    _ = foldersVm.LoadAsync();
                    _ = codebaseVm.RefreshAsync();
                };
            }

            // The Workspaces page's Codebase button now lands on the native page
            // with that workspace selected, instead of opening a browser.
            foldersVm.OpenCodebaseRequested += root =>
            {
                ShowOnly(this.FindControl<Control>("CodebasePanel"));
                codebaseVm.FocusWorkspace(root);
            };
        }

        RestoreWindowBounds();
    }

    private void ShowOnly(Control? panel)
    {
        foreach (var name in new[] { "ChatPanel", "WorkspacesPanel", "CodebasePanel", "MemoryPanel", "SettingsPanel" })
        {
            if (this.FindControl<Control>(name) is { } control)
                control.IsVisible = control == panel;
        }

        if (_viewModel is not null)
        {
            _viewModel.ActiveSection =
                panel == this.FindControl<Control>("ChatPanel") ? "chat"
                : panel == this.FindControl<Control>("WorkspacesPanel") ? "workspaces"
                : panel == this.FindControl<Control>("CodebasePanel") ? "codebase"
                : panel == this.FindControl<Control>("MemoryPanel") ? "memories"
                : "settings";
        }

        if (this.FindControl<Control>("WorkspacesPanel")?.DataContext is FoldersViewModel folders)
        {
            if (panel == this.FindControl<Control>("WorkspacesPanel"))
            {
                folders.StartLiveRefresh();
            }
            else
            {
                folders.StopLiveRefresh();
            }
        }

        if (panel == this.FindControl<Control>("ChatPanel"))
        {
            if (this.FindControl<ChatView>("ChatPanel")?.DataContext is ChatViewModel chatVm)
            {
                _ = chatVm.LoadAsync();
            }
        }
        else if (panel == this.FindControl<Control>("SettingsPanel"))
        {
            if (this.FindControl<SettingsView>("SettingsPanel")?.DataContext is SettingsViewModel settingsVm)
            {
                _ = settingsVm.LoadAsync();
            }
        }
    }

    private void SidebarChat_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ChatPanel"));

    private void SidebarWorkspaces_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("WorkspacesPanel"));

    private void SidebarCodebase_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("CodebasePanel"));

    private void SidebarMemory_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("MemoryPanel"));

    private void SidebarSettings_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("SettingsPanel"));

    private async void CopyMemoryId_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MemoryDto memory }) return;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                var data = new Avalonia.Input.DataTransfer();
                data.Add(Avalonia.Input.DataTransferItem.CreateText(memory.Id));
                await clipboard.SetDataAsync(data);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Copying the memory id failed");
        }
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (_viewModel != null)
        {
            await _viewModel.InitializeAsync();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_restoring || _settingsStore is null)
        {
            return;
        }

        if (change.Property.Name == "Position" ||
            change.Property.Name == "ClientSize" ||
            change.Property.Name == "WindowState")
        {
            _saveDebounceTimer.Stop();
            _saveDebounceTimer.Start();
        }
    }

    private DispatcherTimer CreateSaveTimer()
    {
        var timer = new DispatcherTimer
        {
            Interval = System.TimeSpan.FromMilliseconds(500)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            SaveWindowBounds();
        };
        return timer;
    }

    private void RestoreWindowBounds()
    {
        if (_settingsStore?.GetWindowBounds() is not { } bounds)
        {
            return;
        }

        try
        {
            _restoring = true;
            WindowStartupLocation = WindowStartupLocation.Manual;

            if (bounds.IsMaximized)
            {
                Width = bounds.Width;
                Height = bounds.Height;
                WindowState = WindowState.Maximized;
                return;
            }

            Width = bounds.Width;
            Height = bounds.Height;

            if (IsOnAnyScreen(bounds.X, bounds.Y))
            {
                Position = new PixelPoint((int)bounds.X, (int)bounds.Y);
            }
            else
            {
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
        }
        finally
        {
            _restoring = false;
        }
    }

    private bool IsOnAnyScreen(double x, double y)
    {
        try
        {
            var screens = Screens?.All;
            if (screens is null)
            {
                return true;
            }

            foreach (var screen in screens)
            {
                if (screen.WorkingArea.Contains(new PixelPoint((int)x, (int)y)))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            // Fail-safe: assume visible when screen enumeration is unavailable.
            return true;
        }
    }

    private void SaveWindowBounds()
    {
        if (_settingsStore is null || WindowState == WindowState.Minimized)
        {
            return;
        }

        try
        {
            if (WindowState == WindowState.Maximized)
            {
                var previous = _settingsStore.GetWindowBounds();
                var width = previous?.Width ?? Width;
                var height = previous?.Height ?? Height;
                var x = previous?.X ?? Position.X;
                var y = previous?.Y ?? Position.Y;
                _settingsStore.SaveWindowBounds(new DesktopSettingsStore.WindowBounds(x, y, width, height, true));
                return;
            }

            _settingsStore.SaveWindowBounds(
                new DesktopSettingsStore.WindowBounds(Position.X, Position.Y, Width, Height, false));
        }
        catch (Exception ex)
        {
            // Fail-safe: never disrupt the window for a settings write.
            _logger?.LogDebug(ex, "Saving window bounds failed");
        }
    }
}
