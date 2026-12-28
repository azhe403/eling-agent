using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The window shell: sidebar navigation, the instance switcher, and whichever
/// instance is active. Every page view model lives in that instance's own
/// context; the shell only holds the context and the chrome around it.
/// </summary>
public class MainViewModel : ViewModelBase, IDisposable
{
    private readonly InstancesViewModel _instances;
    private readonly InstanceContextFactory _contexts;
    private readonly ILogger<MainViewModel> _logger;
    private readonly ILoggerFactory _loggerFactory;
    private readonly DesktopSettingsStore? _settingsStore;
    private readonly INativeToastService? _nativeToasts;
    private readonly SemaphoreSlim _activationGate = new(1, 1);

    private InstanceContext? _activeContext;
    private NotificationStream? _notificationStream;
    private NotificationCenterViewModel _notificationCenter = new();
    private MemoryViewModel? _statusMemory;

    private string _statusText = "Starting...";
    private bool _isConnected;
    private string _sseStatus = "connecting";
    private bool _isSidebarCollapsed;
    private bool _isWindowNarrow;
    private string _activeSection = "chat";

    public MainViewModel(
        InstancesViewModel instances,
        InstanceContextFactory contexts,
        ILogger<MainViewModel> logger,
        ILoggerFactory loggerFactory,
        DesktopSettingsStore? settingsStore = null,
        INativeToastService? nativeToasts = null)
    {
        _instances = instances;
        _contexts = contexts;
        _logger = logger;
        _loggerFactory = loggerFactory;
        _settingsStore = settingsStore;
        _nativeToasts = nativeToasts;
        _isSidebarCollapsed = _settingsStore?.GetSidebarCollapsed() ?? false;

        ToggleSidebarCommand = ReactiveCommand.Create(() => { IsSidebarCollapsed = !IsSidebarCollapsed; });

        _instances.ActiveChanged += OnActiveChanged;
        _instances.InstanceRemoved += OnInstanceRemoved;
        if (_settingsStore is not null) _settingsStore.OsToastEnabledChanged += OnOsToastEnabledChanged;
    }

    private void OnOsToastEnabledChanged(bool enabled) => NotificationCenter.OnOsToastSettingChanged();

    /// <summary>Raised when the shell finished switching to another instance.</summary>
    public event Action? ActiveContextChanged;

    public InstancesViewModel Instances => _instances;

    public InstanceContext? ActiveContext
    {
        get => _activeContext;
        private set
        {
            this.RaiseAndSetIfChanged(ref _activeContext, value);
            this.RaisePropertyChanged(nameof(ConnectionDetails));
        }
    }

    public NotificationCenterViewModel NotificationCenter
    {
        get => _notificationCenter;
        private set => this.RaiseAndSetIfChanged(ref _notificationCenter, value);
    }

    public string StatusText { get => _statusText; set => this.RaiseAndSetIfChanged(ref _statusText, value); }
    public bool IsConnected { get => _isConnected; set => this.RaiseAndSetIfChanged(ref _isConnected, value); }
    public string SseStatus { get => _sseStatus; set => this.RaiseAndSetIfChanged(ref _sseStatus, value); }

    public string ConnectionDetails => ActiveContext?.Connection.BaseUrl ?? "Disconnected";

    /// <summary>
    /// Whether the shell window is visible and focused. The OS toast is the
    /// out-of-window channel, so the notification center reads this at toast
    /// time (a delegate, never a stale copy).
    /// </summary>
    public bool IsWindowActive { get; set; } = true;

    /// <summary>
    /// The sidebar shows icons only: the user's own choice, which is stored, or a window too
    /// narrow for both the sidebar and a page.
    /// </summary>
    public bool IsSidebarCollapsed
    {
        get => _isSidebarCollapsed || _isWindowNarrow;
        set
        {
            if (_isWindowNarrow || _isSidebarCollapsed == value) return;
            _isSidebarCollapsed = value;
            RaiseSidebar();
            _settingsStore?.SetSidebarCollapsed(value);
        }
    }

    public bool IsWindowNarrow
    {
        get => _isWindowNarrow;
        set
        {
            if (_isWindowNarrow == value) return;
            this.RaiseAndSetIfChanged(ref _isWindowNarrow, value);
            RaiseSidebar();
        }
    }

    public bool IsSidebarExpanded => !IsSidebarCollapsed;
    public double SidebarWidth => IsSidebarCollapsed ? 64 : 220;
    public string SidebarToggleGlyph => IsSidebarCollapsed ? "»" : "«";
    public string SidebarToggleLabel => IsSidebarCollapsed ? "Expand" : "Collapse";

    private void RaiseSidebar()
    {
        this.RaisePropertyChanged(nameof(IsSidebarCollapsed));
        this.RaisePropertyChanged(nameof(IsSidebarExpanded));
        this.RaisePropertyChanged(nameof(SidebarWidth));
        this.RaisePropertyChanged(nameof(SidebarToggleGlyph));
        this.RaisePropertyChanged(nameof(SidebarToggleLabel));
    }

    public string ActiveSection
    {
        get => _activeSection;
        set
        {
            if (_activeSection == value) return;
            this.RaiseAndSetIfChanged(ref _activeSection, value);
            this.RaisePropertyChanged(nameof(IsHomeActive));
            this.RaisePropertyChanged(nameof(IsChatActive));
            this.RaisePropertyChanged(nameof(IsWorkspacesActive));
            this.RaisePropertyChanged(nameof(IsCodebaseActive));
            this.RaisePropertyChanged(nameof(IsMemoryActive));
            this.RaisePropertyChanged(nameof(IsApprovalsActive));
            this.RaisePropertyChanged(nameof(IsAuditActive));
            this.RaisePropertyChanged(nameof(IsToolsActive));
            this.RaisePropertyChanged(nameof(IsDatabasesActive));
            this.RaisePropertyChanged(nameof(IsLogsActive));
            this.RaisePropertyChanged(nameof(IsCommitLeaseActive));
            this.RaisePropertyChanged(nameof(IsDocsActive));
            this.RaisePropertyChanged(nameof(IsShellActive));
            this.RaisePropertyChanged(nameof(IsShellJobsActive));
            this.RaisePropertyChanged(nameof(IsApikerActive));
            this.RaisePropertyChanged(nameof(IsJudgeActive));
            this.RaisePropertyChanged(nameof(IsSettingsActive));
            this.RaisePropertyChanged(nameof(ActiveSectionTitle));
        }
    }

    public string ActiveSectionTitle => ActiveSection switch
    {
        "home" => "Dashboard",
        "chat" => "Chat",
        "workspaces" => "Workspaces",
        "codebase" => "Codebase",
        "memories" => "Memories",
        "approvals" => "Approvals",
        "audit" => "Audit Trail",
        "tools" => "Tools",
        "databases" => "Databases",
        "logs" => "Logs",
        "commitlease" => "Commit Lease",
        "docs" => "Docs",
        "shell" => "Shell",
        "shelljobs" => "Shell Jobs",
        "apiker" => "Apiker",
        "judge" => "Judge",
        "settings" => "Settings",
        _ => "Eling",
    };

    public bool IsHomeActive => ActiveSection == "home";
    public bool IsChatActive => ActiveSection == "chat";
    public bool IsWorkspacesActive => ActiveSection == "workspaces";
    public bool IsCodebaseActive => ActiveSection == "codebase";
    public bool IsMemoryActive => ActiveSection == "memories";
    public bool IsApprovalsActive => ActiveSection == "approvals";
    public bool IsAuditActive => ActiveSection == "audit";
    public bool IsToolsActive => ActiveSection == "tools";
    public bool IsDatabasesActive => ActiveSection == "databases";
    public bool IsLogsActive => ActiveSection == "logs";
    public bool IsCommitLeaseActive => ActiveSection == "commitlease";
    public bool IsDocsActive => ActiveSection == "docs";
    public bool IsShellActive => ActiveSection == "shell";
    public bool IsShellJobsActive => ActiveSection == "shelljobs";
    public bool IsApikerActive => ActiveSection == "apiker";
    public bool IsJudgeActive => ActiveSection == "judge";
    public bool IsSettingsActive => ActiveSection == "settings";

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleSidebarCommand { get; }

    public async Task InitializeAsync()
    {
        try
        {
            _logger.LogInformation("Initializing desktop UI...");
            StatusText = "Connecting to backend...";
            var row = _instances.ActiveRow;
            if (row is null)
            {
                StatusText = "No instance configured";
                return;
            }

            await ActivateInstanceAsync(row);
            await _instances.RefreshStatusesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize");
            StatusText = $"Backend error: {ex.Message}";
            IsConnected = false;
        }
    }

    private void OnActiveChanged(InstanceRowViewModel row) => _ = ActivateInstanceAsync(row);

    private void OnInstanceRemoved(ElingInstance instance) => _ = RemoveContextAsync(instance.Id);

    private async Task RemoveContextAsync(string instanceId)
    {
        await _activationGate.WaitAsync();
        try
        {
            _contexts.Remove(instanceId);
        }
        finally
        {
            _activationGate.Release();
        }
    }

    /// <summary>
    /// Switches the shell to one instance: the previous context's streams stop,
    /// the next context is created (or reused) and activated, and the shell
    /// chrome is repointed at it.
    /// </summary>
    private async Task ActivateInstanceAsync(InstanceRowViewModel row)
    {
        await _activationGate.WaitAsync();
        try
        {
            var previous = _activeContext;
            if (previous is not null)
            {
                await previous.DeactivateAsync();
                DetachMemoryStatus();
            }

            var context = _contexts.GetOrCreate(row.Model, row.Connection);
            context.SseStatusChanged -= OnContextSseStatusChanged;
            context.SseStatusChanged += OnContextSseStatusChanged;
            await context.ActivateAsync();

            ActiveContext = context;
            IsConnected = context.Connection.BaseUrl is not null;
            context.Memory.IsConnected = IsConnected;
            AttachMemoryStatus(context.Memory);
            SseStatus = context.SseStatus;
            StartNotificationStream(context);
            StatusText = IsConnected ? $"Connected to {context.Connection.BaseUrl}" : "Disconnected";
            ActiveContextChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to activate instance {Instance}", row.Model.Id);
            StatusText = $"Backend error: {ex.Message}";
            IsConnected = false;
        }
        finally
        {
            _activationGate.Release();
        }
    }

    private void OnContextSseStatusChanged(string status)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            SseStatus = status;
            this.RaisePropertyChanged(nameof(ConnectionDetails));
        });
    }

    /// <summary>
    /// The notification feed belongs to the active instance: switching rebuilds
    /// the center and moves the stream to the new address.
    /// </summary>
    private void StartNotificationStream(InstanceContext context)
    {
        _notificationStream?.Dispose();
        _notificationStream = null;
        NotificationCenter = new NotificationCenterViewModel(
            context.Api,
            _nativeToasts,
            isOsToastEnabled: () => _settingsStore?.GetOsToastEnabled() ?? false,
            setOsToastEnabled: enabled => _settingsStore?.SetOsToastEnabled(enabled),
            isWindowActive: () => IsWindowActive);
        _ = NotificationCenter.CheckNativeToastsAsync();

        var baseUrl = context.Connection.BaseUrl;
        if (baseUrl is null)
        {
            return;
        }

        var stream = new NotificationStream(baseUrl, _loggerFactory.CreateLogger<NotificationStream>(), context.Api.HttpClientFactory);
        var center = NotificationCenter;
        stream.SnapshotReceived += snapshot =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => center.ApplySnapshot(snapshot));
        stream.Start();
        _notificationStream = stream;
    }

    private void AttachMemoryStatus(MemoryViewModel memory)
    {
        DetachMemoryStatus();
        _statusMemory = memory;
        memory.PropertyChanged += OnMemoryPropertyChanged;
    }

    private void DetachMemoryStatus()
    {
        if (_statusMemory is null)
        {
            return;
        }

        _statusMemory.PropertyChanged -= OnMemoryPropertyChanged;
        _statusMemory = null;
    }

    /// <summary>
    /// The memory page owns its status line; the shell footer shows it, exactly
    /// as it did when the page lived on this view model.
    /// </summary>
    private void OnMemoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MemoryViewModel.StatusText) || sender is not MemoryViewModel memory)
        {
            return;
        }

        if (!string.IsNullOrEmpty(memory.StatusText))
        {
            StatusText = memory.StatusText;
        }
    }

    public void Dispose()
    {
        _instances.ActiveChanged -= OnActiveChanged;
        _instances.InstanceRemoved -= OnInstanceRemoved;
        if (_settingsStore is not null) _settingsStore.OsToastEnabledChanged -= OnOsToastEnabledChanged;
        _notificationStream?.Dispose();
        _notificationStream = null;
        _contexts.DisposeAll();
    }
}
