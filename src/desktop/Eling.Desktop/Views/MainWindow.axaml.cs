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
    private static readonly string[] PanelNames =
        ["HomePanel", "ChatPanel", "WorkspacesPanel", "CodebasePanel", "ApprovalsPanel", "DatabasesPanel", "AuditTrailPanel", "ToolsPanel", "JudgePanel", "LogsPanel", "CommitLeasePanel", "DocsPanel", "ShellPanel", "ShellJobsPanel", "ApikerPanel", "MemoryPanel", "SettingsPanel"];

    /// <summary>Below this the expanded sidebar leaves too little room for a page.</summary>
    private const double NarrowWindowWidth = 680;

    private readonly MainViewModel? _viewModel;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly ILogger<MainWindow>? _logger;
    private readonly DispatcherTimer _saveDebounceTimer;
    private Control? _currentPanel;
    private bool _restoring;
    private bool _closeToTrayPromptOpen;

    /// <summary>
    /// Set by the tray's Exit item before shutting down. A real quit must never be
    /// turned into a hide, or the app becomes impossible to close from the tray.
    /// </summary>
    public bool ForceClose { get; set; }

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
        MinWidth = DesktopSettingsStore.MinWindowWidth;
        MinHeight = DesktopSettingsStore.MinWindowHeight;

        if (Application.Current is App { Services: not null } app)
        {
            this.FindControl<SettingsView>("SettingsPanel")?.DataContext =
                app.Services.GetRequiredService<SettingsViewModel>();

            _viewModel.ActiveContextChanged += BindActiveContext;
            BindActiveContext();
        }

        RestoreWindowBounds();

        // The native toast is the out-of-window channel: keep the flag the
        // notification center reads at toast time in sync with reality.
        Activated += (_, _) => UpdateWindowActiveState();
        Activated += (_, _) => _ = (this.FindControl<SettingsView>("SettingsPanel")?.DataContext as SettingsViewModel)?.OnWindowActivatedAsync();
        Deactivated += (_, _) => UpdateWindowActiveState();
    }

    private void UpdateWindowActiveState()
    {
        if (_viewModel is not null)
        {
            _viewModel.IsWindowActive = IsActive && WindowState != WindowState.Minimized;
        }
    }

    /// <summary>
    /// Points every page panel at the active instance's view models and
    /// re-attaches the per-context wiring (the Workspaces page's Codebase
    /// button). Runs on startup and after every instance switch.
    /// </summary>
    private void BindActiveContext()
    {
        // The outgoing context's page timers must not keep polling an
        // instance that is no longer active; the incoming page restarts its own.
        if (this.FindControl<Control>("ApprovalsPanel")?.DataContext is ApprovalsViewModel previousApprovals)
        {
            previousApprovals.StopLive();
        }

        if (this.FindControl<Control>("WorkspacesPanel")?.DataContext is FoldersViewModel previousFolders)
        {
            previousFolders.StopLiveRefresh();
            previousFolders.OpenCodebaseRequested -= OnOpenCodebaseRequested;
        }

        if (this.FindControl<Control>("LogsPanel")?.DataContext is LogsViewModel previousLogs)
        {
            previousLogs.StopLive();
        }

        if (this.FindControl<Control>("ShellJobsPanel")?.DataContext is ShellJobsViewModel previousShellJobs)
        {
            previousShellJobs.StopLiveRefresh();
        }

        if (this.FindControl<Control>("CommitLeasePanel")?.DataContext is CommitLeaseViewModel previousLeases)
        {
            previousLeases.StopLive();
        }

        if (this.FindControl<Control>("DocsPanel")?.DataContext is DocsViewModel previousDocs)
        {
            previousDocs.StopLive();
        }

        var context = _viewModel?.ActiveContext;

        if (this.FindControl<Control>("HomePanel")?.DataContext is HomeViewModel previousHome)
        {
            previousHome.PageRequested -= OnHomePageRequested;
            previousHome.SetShown(false);
        }

        this.FindControl<HomeView>("HomePanel")?.DataContext = context?.Home;
        context?.Home.PageRequested += OnHomePageRequested;

        if (this.FindControl<ChatView>("ChatPanel")?.DataContext is ChatViewModel previousChat)
        {
            previousChat.OpenProvidersRequested -= OnOpenProvidersRequested;
        }

        this.FindControl<ChatView>("ChatPanel")?.DataContext = context?.Chat;
        context?.Chat.OpenProvidersRequested += OnOpenProvidersRequested;
        var folders = context?.Folders;
        this.FindControl<FoldersView>("WorkspacesPanel")?.DataContext = folders;
        this.FindControl<CodebaseView>("CodebasePanel")?.DataContext = context?.Codebase;
        this.FindControl<ApprovalsView>("ApprovalsPanel")?.DataContext = context?.Approvals;
        this.FindControl<DatabasesView>("DatabasesPanel")?.DataContext = context?.Databases;
        this.FindControl<AuditTrailView>("AuditTrailPanel")?.DataContext = context?.Audit;
        this.FindControl<ToolsView>("ToolsPanel")?.DataContext = context?.Tools;
        if (this.FindControl<JudgeView>("JudgePanel")?.DataContext is JudgeViewModel previousJudge)
        {
            previousJudge.OpenProvidersRequested -= OnOpenProvidersRequested;
        }

        this.FindControl<JudgeView>("JudgePanel")?.DataContext = context?.Judge;
        context?.Judge.OpenProvidersRequested += OnOpenProvidersRequested;
        this.FindControl<LogsView>("LogsPanel")?.DataContext = context?.Logs;
        this.FindControl<CommitLeaseView>("CommitLeasePanel")?.DataContext = context?.CommitLeases;
        this.FindControl<DocsView>("DocsPanel")?.DataContext = context?.Docs;
        this.FindControl<ShellSettingsView>("ShellPanel")?.DataContext = context?.Shell;
        this.FindControl<ShellJobsView>("ShellJobsPanel")?.DataContext = context?.ShellJobs;
        this.FindControl<ApikerView>("ApikerPanel")?.DataContext = context?.Apiker;
        this.FindControl<Grid>("MemoryPanel")?.DataContext = context?.Memory;

        // The Workspaces page's Codebase button lands on the native page with
        // that workspace selected. The handler reads the current context; the
        // previous instance's view model was detached above.
        folders?.OpenCodebaseRequested += OnOpenCodebaseRequested;

        if (_currentPanel is not null)
        {
            ShowOnly(_currentPanel);
        }
    }

    private void OnOpenProvidersRequested()
    {
        var settings = this.FindControl<SettingsView>("SettingsPanel");
        (settings?.DataContext as SettingsViewModel)?.ShowChatProviders();
        ShowOnly(settings);
    }

    private void OnOpenCodebaseRequested(string root)
    {
        if (_viewModel?.ActiveContext is not { } context)
        {
            return;
        }

        ShowOnly(this.FindControl<Control>("CodebasePanel"));
        context.Codebase.FocusWorkspace(root);
    }

    private void ShowOnly(Control? panel)
    {
        _currentPanel = panel;
        foreach (var name in PanelNames)
        {
            if (this.FindControl<Control>(name) is { } control)
                control.IsVisible = ReferenceEquals(control, panel);
        }

        if (_viewModel is not null)
        {
            _viewModel.ActiveSection = panel?.Name switch
            {
                "ChatPanel" => "chat",
                "WorkspacesPanel" => "workspaces",
                "CodebasePanel" => "codebase",
                "ApprovalsPanel" => "approvals",
                "DatabasesPanel" => "databases",
                "HomePanel" => "home",
                "AuditTrailPanel" => "audit",
                "ToolsPanel" => "tools",
                "JudgePanel" => "judge",
                "LogsPanel" => "logs",
                "CommitLeasePanel" => "commitlease",
                "DocsPanel" => "docs",
                "ShellPanel" => "shell",
                "ShellJobsPanel" => "shelljobs",
                "ApikerPanel" => "apiker",
                "MemoryPanel" => "memories",
                "SettingsPanel" => "settings",
                _ => _viewModel.ActiveSection,
            };
        }

        if (_viewModel?.ActiveContext is { } context)
        {
            if (ReferenceEquals(panel, this.FindControl<Control>("ApprovalsPanel")))
            {
                _ = context.Approvals.LoadAsync();
                context.Approvals.StartLive();
            }
            else
            {
                context.Approvals.StopLive();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("WorkspacesPanel")))
            {
                context.Folders.StartLiveRefresh();
            }
            else
            {
                context.Folders.StopLiveRefresh();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("ChatPanel")))
            {
                _ = context.Chat.LoadAsync();
            }
            else if (ReferenceEquals(panel, this.FindControl<Control>("MemoryPanel")))
            {
                _ = context.Memory.OpenAsync();
            }
            else if (ReferenceEquals(panel, this.FindControl<Control>("JudgePanel")))
            {
                _ = context.Judge.LoadAsync();
            }
            else if (ReferenceEquals(panel, this.FindControl<Control>("LogsPanel")))
            {
                _ = context.Logs.LoadAsync();
            }
            else if (ReferenceEquals(panel, this.FindControl<Control>("DatabasesPanel")))
            {
                _ = context.Databases.LoadAsync();
            }

            // A tail left running while the page is hidden would keep an SSE
            // connection (and UI updates) on a page nobody is looking at.
            if (!ReferenceEquals(panel, this.FindControl<Control>("LogsPanel")))
            {
                context.Logs.StopLive();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("ShellJobsPanel")))
            {
                _ = context.ShellJobs.LoadAsync();
                _ = context.ShellJobs.Scope.LoadAsync();
                context.ShellJobs.StartLiveRefresh();
            }
            else
            {
                context.ShellJobs.StopLiveRefresh();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("CommitLeasePanel")))
            {
                _ = context.CommitLeases.OpenAsync();
                context.CommitLeases.StartLive();
            }
            else
            {
                context.CommitLeases.StopLive();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("DocsPanel")))
            {
                _ = context.Docs.OpenAsync();
                context.Docs.StartLive();
            }
            else
            {
                context.Docs.StopLive();
            }

            var isHome = ReferenceEquals(panel, this.FindControl<Control>("HomePanel"));
            context.Home.SetShown(isHome);
            if (isHome)
            {
                context.Home.SetStreamStatus(context.SseStatus);
                _ = context.Home.LoadAsync();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("ShellPanel")))
            {
                _ = context.Shell.LoadAsync();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("ApikerPanel")))
            {
                _ = context.Apiker.LoadAsync();
            }

            if (ReferenceEquals(panel, this.FindControl<Control>("AuditTrailPanel")))
            {
                _ = context.Audit.LoadAsync();
            }
        }

        if (ReferenceEquals(panel, this.FindControl<Control>("SettingsPanel")) &&
            this.FindControl<SettingsView>("SettingsPanel")?.DataContext is SettingsViewModel settingsVm)
        {
            _ = settingsVm.LoadAsync();
        }
    }

    private void SidebarHome_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("HomePanel"));

    private void OnHomePageRequested(string section) => ShowOnly(this.FindControl<Control>(section switch
    {
        "memories" => "MemoryPanel",
        "workspaces" => "WorkspacesPanel",
        "codebase" => "CodebasePanel",
        "databases" => "DatabasesPanel",
        "audit" => "AuditTrailPanel",
        "tools" => "ToolsPanel",
        "commitlease" => "CommitLeasePanel",
        _ => "HomePanel"
    }));

    private void SidebarChat_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ChatPanel"));

    private void SidebarWorkspaces_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("WorkspacesPanel"));

    private void SidebarCodebase_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("CodebasePanel"));

    private void SidebarApprovals_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ApprovalsPanel"));

    private void SidebarDatabases_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("DatabasesPanel"));

    private void SidebarAudit_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("AuditTrailPanel"));

    private void SidebarTools_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ToolsPanel"));

    private void SidebarJudge_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("JudgePanel"));

    private void SidebarLogs_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("LogsPanel"));

    private void SidebarCommitLease_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("CommitLeasePanel"));

    private void SidebarDocs_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("DocsPanel"));

    private void SidebarShell_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ShellPanel"));

    private void SidebarShellJobs_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ShellJobsPanel"));

    private void SidebarApiker_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("ApikerPanel"));

    private void SidebarMemory_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("MemoryPanel"));

    private void SidebarSettings_Click(object? sender, RoutedEventArgs e) =>
        ShowOnly(this.FindControl<Control>("SettingsPanel"));

    private void InstanceFlyout_Opened(object? sender, EventArgs e) =>
        _ = _viewModel?.Instances.RefreshStatusesGuardedAsync();

    private void InstanceRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: InstanceRowViewModel row })
        {
            _viewModel?.Instances.Activate(row);
            this.FindControl<Button>("InstanceButton")?.Flyout?.Hide();
        }
    }

    private void ToggleAddInstance_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Instances.IsAddFormOpen = !_viewModel.Instances.IsAddFormOpen;
        }
    }

    private async void TestAddInstance_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is not null)
        {
            await _viewModel.Instances.TestNewInstanceAsync();
        }
    }

    private void AddInstance_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        var instances = _viewModel.Instances;
        if (instances.AddInstance(instances.NewInstanceName, instances.NewInstanceAddress, instances.NewAccessClientId, instances.NewAccessClientSecret) is null)
        {
            instances.NewInstanceName = "";
            instances.NewInstanceAddress = "";
            instances.IsAddFormOpen = false;
        }
    }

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

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // Only the user's own X is diverted; an app or OS shutdown must proceed.
        var closeToTray = _settingsStore?.GetCloseToTray() == true;
        _logger?.LogInformation(
            "Window closing: reason={Reason} force={Force} closeToTray={CloseToTray}",
            e.CloseReason,
            ForceClose,
            closeToTray);

        if (!ForceClose && e.CloseReason == WindowCloseReason.WindowClosing && _settingsStore is { } store)
        {
            // First close: ask once (tray or exit) instead of silently picking one.
            if (!store.HasCloseToTrayChoice())
            {
                e.Cancel = true;
                if (!_closeToTrayPromptOpen)
                {
                    _closeToTrayPromptOpen = true;
                    Dispatcher.UIThread.Post(AskCloseToTrayAsync, DispatcherPriority.Background);
                }

                return;
            }

            if (closeToTray)
            {
                e.Cancel = true;
                SaveWindowBounds();
                Hide();
                return;
            }
        }

        base.OnClosing(e);
    }

    protected override async void OnLoaded(RoutedEventArgs e)
    {
        base.OnLoaded(e);
        if (_viewModel != null)
        {
            await _viewModel.InitializeAsync();
        }
    }

    /// <summary>
    /// First-close question. The answer is remembered either way; "keep in tray"
    /// hides the window, "exit" closes it for real (the stored choice lets the
    /// second Close through).
    /// </summary>
    private async void AskCloseToTrayAsync()
    {
        try
        {
            // A dismissed dialog counts as "exit on close" so the question never nags again.
            var keepInTray = await new CloseToTrayDialog().ShowDialog<bool?>(this);
            _settingsStore?.SetCloseToTray(keepInTray ?? false);
            if (keepInTray == true)
            {
                SaveWindowBounds();
                Hide();
            }
            else
            {
                Close();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Close-to-tray prompt failed; keeping the default");
        }
        finally
        {
            _closeToTrayPromptOpen = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ClientSizeProperty && _viewModel is not null)
        {
            _viewModel.IsWindowNarrow = ClientSize.Width < NarrowWindowWidth;
        }

        if (_restoring || _settingsStore is null)
        {
            return;
        }

        if (change.Property.Name == "Position" ||
            change.Property.Name == "ClientSize" ||
            change.Property.Name == "WindowState")
        {
            if (change.Property.Name == "WindowState")
            {
                UpdateWindowActiveState();
            }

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
