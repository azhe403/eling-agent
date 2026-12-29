using System;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Settings page: one section at a time. Chat providers and Logs belong to the active
/// instance and are replaced when it changes; the rest belongs to this desktop.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private const string NotSavedText = "Not saved: the settings file of this app could not be written. The earlier choice stays.";

    private readonly Func<SettingsInstance?> _activeInstance;
    private readonly DesktopSettingsStore _settings;
    private readonly INativeToastService? _toasts;
    private readonly ITerminalLauncher? _terminal;
    private readonly ILogger<SettingsViewModel> _logger;
    private SettingsSection _section;
    private SettingsInstance? _instance;
    private ChatProvidersViewModel? _providers;
    private LogSettingsViewModel? _logs;
    private DataBackupViewModel? _backupViewModel;
    private UpdateViewModel? _updateViewModel;
    private AllowRulesViewModel? _allowPatterns;
    private bool _isShown;
    private bool _isCloseToTray;
    private bool _isOsToastEnabled;
    private bool _isAutoApproval;
    private bool _isAddingInstance;
    private string _newInstanceName = "";
    private string _newInstanceAddress = "";
    private string _newAccessClientId = "";
    private string _newAccessClientSecret = "";
    private bool _isTestingAdd;
    private int _addTestVersion;

    public SettingsViewModel(
        Func<SettingsInstance?> activeInstance,
        InstancesViewModel instances,
        DesktopSettingsStore settings,
        ILogger<SettingsViewModel> logger,
        INativeToastService? toasts = null,
        ITerminalLauncher? terminal = null)
    {
        _activeInstance = activeInstance;
        Instances = instances;
        _settings = settings;
        _logger = logger;
        _toasts = toasts;
        _terminal = terminal;
        _settings.CloseToTrayChanged += _ => OnSaved(CloseToTrayMessage);
        _settings.OsToastEnabledChanged += _ => OnSaved(OsToastMessage);
        ReadDesktopSettings();
    }

    public InstancesViewModel Instances { get; }

    public SettingsSection Section
    {
        get => _section;
        private set
        {
            this.RaiseAndSetIfChanged(ref _section, value);
            this.RaisePropertyChanged(nameof(IsChatProviders));
            this.RaisePropertyChanged(nameof(IsInstances));
            this.RaisePropertyChanged(nameof(IsApprovals));
            this.RaisePropertyChanged(nameof(IsAllowPatterns));
            this.RaisePropertyChanged(nameof(IsApp));
            this.RaisePropertyChanged(nameof(IsLogs));
            this.RaisePropertyChanged(nameof(IsBackup));
            this.RaisePropertyChanged(nameof(IsUpdates));
        }
    }

    public bool IsChatProviders => Section == SettingsSection.ChatProviders;
    public bool IsApprovals => Section == SettingsSection.Approvals;
    public bool IsAllowPatterns => Section == SettingsSection.AllowPatterns;
    public bool IsInstances => Section == SettingsSection.Instances;
    public bool IsApp => Section == SettingsSection.App;
    public bool IsLogs => Section == SettingsSection.Logs;

    public bool IsBackup => Section == SettingsSection.Backup;
    public bool IsUpdates => Section == SettingsSection.Updates;

    public DataBackupViewModel? Backup { get => _backupViewModel; private set => this.RaiseAndSetIfChanged(ref _backupViewModel, value); }

    public UpdateViewModel? Updates { get => _updateViewModel; private set => this.RaiseAndSetIfChanged(ref _updateViewModel, value); }

    /// <summary>The saved allow patterns of the active instance; null until one is connected.</summary>
    public AllowRulesViewModel? AllowPatterns { get => _allowPatterns; private set => this.RaiseAndSetIfChanged(ref _allowPatterns, value); }

    /// <summary>Null until an instance is connected.</summary>
    public ChatProvidersViewModel? Providers { get => _providers; private set => this.RaiseAndSetIfChanged(ref _providers, value); }

    public LogSettingsViewModel? Logs { get => _logs; private set => this.RaiseAndSetIfChanged(ref _logs, value); }

    public bool HasInstance => _instance is not null;

    /// <summary>The instance these settings are stored on. Not the highlighted one: switching takes a moment.</summary>
    public string InstanceName => Instances.Items.FirstOrDefault(row => row.Model.Id == _instance?.Id)?.Name ?? "";

    public string ProvidersIntro => $"The first provider that is turned on is used for new chats. Each chat remembers its own choice. Stored on {InstanceName}.";

    public string LogsIntro => $"Shared by every Eling process of this user on {InstanceName}.";

    public bool IsCloseToTray => _isCloseToTray;
    public bool IsOsToastEnabled => _isOsToastEnabled;
    public bool IsOsToastSupported => _toasts?.IsSupported ?? false;
    public string OsToastText => IsOsToastSupported ? "When the window is hidden" : "Not available on this system";

    /// <summary>New chats run tools without asking.</summary>
    public bool IsAutoApproval => _isAutoApproval;
    public bool IsAskApproval => !_isAutoApproval;

    public ControlMessage CloseToTrayMessage { get; } = new();
    public ControlMessage OsToastMessage { get; } = new();
    public ControlMessage ApprovalMessage { get; } = new();

    public bool IsAddingInstance { get => _isAddingInstance; private set => this.RaiseAndSetIfChanged(ref _isAddingInstance, value); }
    public string NewInstanceName { get => _newInstanceName; set => this.RaiseAndSetIfChanged(ref _newInstanceName, value); }
    public string NewInstanceAddress { get => _newInstanceAddress; set { if (_newInstanceAddress != value) InvalidateAddTest(); this.RaiseAndSetIfChanged(ref _newInstanceAddress, value); } }

    /// <summary>Optional Cloudflare Access service token: the Client ID is saved with the instance.</summary>
    public string NewAccessClientId { get => _newAccessClientId; set { if (_newAccessClientId != value) InvalidateAddTest(); this.RaiseAndSetIfChanged(ref _newAccessClientId, value); } }

    /// <summary>Optional Access Client Secret: kept in its own owner-only file, never shown again.</summary>
    public string NewAccessClientSecret { get => _newAccessClientSecret; set { if (_newAccessClientSecret != value) InvalidateAddTest(); this.RaiseAndSetIfChanged(ref _newAccessClientSecret, value); } }
    public ControlMessage AddInstanceMessage { get; } = new();

    /// <summary>The Settings add form's test result; cleared when a field changes or the form closes.</summary>
    public ControlMessage AddTestMessage { get; } = new();

    /// <summary>A test of the Settings add form is running; its Test button is disabled meanwhile.</summary>
    public bool IsTestingAdd { get => _isTestingAdd; private set => this.RaiseAndSetIfChanged(ref _isTestingAdd, value); }
    public ControlMessage InstanceAddedMessage { get; } = new();

    public void ShowChatProviders() => Section = SettingsSection.ChatProviders;
    public void ShowApprovals() => Section = SettingsSection.Approvals;

    public Task ShowAllowPatterns()
    {
        Section = SettingsSection.AllowPatterns;
        return LoadSectionAsync();
    }
    public void ShowInstances() => Section = SettingsSection.Instances;
    public void ShowApp() => Section = SettingsSection.App;
    public void ShowLogs() => Section = SettingsSection.Logs;

    public Task ShowBackup()
    {
        Section = SettingsSection.Backup;
        return LoadSectionAsync();
    }

    public Task ShowUpdates()
    {
        Section = SettingsSection.Updates;
        return LoadSectionAsync();
    }

    /// <summary>The page is on screen. A hidden page does not follow an installation.</summary>
    public void SetShown(bool isShown)
    {
        _isShown = isShown;
        if (Providers is { } providers) providers.IsShown = isShown;
    }

    /// <summary>Loads everything the active instance stores, starting over when it is another instance.</summary>
    public async Task LoadAsync()
    {
        ReadDesktopSettings();
        CloseToTrayMessage.Clear();
        OsToastMessage.Clear();
        ApprovalMessage.Clear();
        _ = CheckToastsAsync();
        var active = _activeInstance();
        if (!ReferenceEquals(active?.Api, _instance?.Api))
        {
            _logger.LogInformation("Settings now show instance {Instance}", active?.Id ?? "(none)");
            if (Providers is { } previous) previous.IsShown = false;
            Providers = active is null ? null : new ChatProvidersViewModel(active.Api, _logger, _terminal, active.IsOnThisComputer) { IsShown = _isShown };
            Logs = active is null ? null : new LogSettingsViewModel(active.Api, _logger);
            Backup?.Dispose();
            Updates?.Dispose();
            Backup = active is null ? null : new DataBackupViewModel(active.Api, _logger);
            Updates = active is null ? null : new UpdateViewModel(active.Api, _logger);
            AllowPatterns = active is null ? null : new AllowRulesViewModel(active.Api);
        }

        _instance = active;
        RaiseInstance();
        if (Providers is { } providers && Logs is { } logs)
        {
            await Task.WhenAll(providers.Load(), logs.LoadAsync(), LoadSectionAsync());
        }
    }

    /// <summary>Backup, updates and allow patterns are read only when their section is on screen.</summary>
    private async Task LoadSectionAsync()
    {
        if (IsAllowPatterns && AllowPatterns is { } allowPatterns)
        {
            await allowPatterns.LoadAsync();
        }
        else if (IsBackup && Backup is { } backup)
        {
            await backup.LoadAsync();
        }
        else if (IsUpdates && Updates is { } updates)
        {
            await updates.LoadAsync();
            _ = updates.FollowAsync();
        }
    }

    /// <summary>The user comes back to Eling, perhaps from a terminal it opened.</summary>
    public Task OnWindowActivatedAsync() => Providers?.CheckAfterTerminalAsync() ?? Task.CompletedTask;

    public void ToggleCloseToTray()
    {
        if (!_settings.SetCloseToTray(!_isCloseToTray)) CloseToTrayMessage.Error(NotSavedText);
    }

    public void ToggleOsToast()
    {
        if (IsOsToastSupported && !_settings.SetOsToastEnabled(!_isOsToastEnabled)) OsToastMessage.Error(NotSavedText);
    }

    public void AskForNewChats() => SetAutoApproval(false);

    public void AutoForNewChats() => SetAutoApproval(true);

    /// <summary>Tests the typed address and token without adding. A result that arrives after the form changed or closed is dropped.</summary>
    public async Task TestAddInstanceAsync()
    {
        var version = _addTestVersion;
        IsTestingAdd = true;
        AddTestMessage.Info("Testing…");
        ProbeOutcome outcome;
        try
        {
            outcome = await Instances.ProbeCandidateAsync(NewInstanceAddress.Trim(), NewAccessClientId.Trim(), NewAccessClientSecret.Trim());
        }
        finally
        {
            IsTestingAdd = false;
        }

        if (!IsAddingInstance || version != _addTestVersion)
        {
            return;
        }

        if (outcome.IsOnline) AddTestMessage.Info(outcome.Message);
        else AddTestMessage.Error(outcome.Message);
    }

    private void InvalidateAddTest()
    {
        _addTestVersion++;
        AddTestMessage.Clear();
    }

    public void ToggleAddInstance()
    {
        InvalidateAddTest();
        AddInstanceMessage.Clear();
        InstanceAddedMessage.Clear();
        IsAddingInstance = !IsAddingInstance;
    }

    public void AddInstance()
    {
        if (Instances.TryAdd(NewInstanceName, NewInstanceAddress, NewAccessClientId, NewAccessClientSecret) is { } error)
        {
            AddInstanceMessage.Error(error);
            return;
        }

        AddInstanceMessage.Clear();
        InstanceAddedMessage.Info($"“{NewInstanceName.Trim()}” was added.");
        NewInstanceName = "";
        NewInstanceAddress = "";
        NewAccessClientId = "";
        NewAccessClientSecret = "";
        IsAddingInstance = false;
    }

    /// <summary>A rename shows in the texts that name the instance.</summary>
    public void RenameInstance(InstanceRowViewModel row)
    {
        Instances.SaveRename(row);
        RaiseInstance();
    }

    private async Task CheckToastsAsync()
    {
        if (_toasts is null) return;
        await _toasts.CheckAsync();
        this.RaisePropertyChanged(nameof(IsOsToastSupported));
        this.RaisePropertyChanged(nameof(OsToastText));
    }

    private void SetAutoApproval(bool isAuto)
    {
        if (_settings.SetAutoApprovalForNewChats(isAuto)) OnSaved(ApprovalMessage);
        else ApprovalMessage.Error(NotSavedText);
    }

    private void OnSaved(ControlMessage message)
    {
        message.Clear();
        ReadDesktopSettings();
    }

    /// <summary>The stored values, not the requested ones: a failed write must not look saved.</summary>
    private void ReadDesktopSettings()
    {
        _isCloseToTray = _settings.GetCloseToTray();
        _isOsToastEnabled = _settings.GetOsToastEnabled();
        _isAutoApproval = _settings.GetAutoApprovalForNewChats();
        this.RaisePropertyChanged(nameof(IsCloseToTray));
        this.RaisePropertyChanged(nameof(IsOsToastEnabled));
        this.RaisePropertyChanged(nameof(IsAutoApproval));
        this.RaisePropertyChanged(nameof(IsAskApproval));
    }

    private void RaiseInstance()
    {
        if (Providers is { } providers) providers.Install.InstanceName = InstanceName;
        this.RaisePropertyChanged(nameof(HasInstance));
        this.RaisePropertyChanged(nameof(InstanceName));
        this.RaisePropertyChanged(nameof(ProvidersIntro));
        this.RaisePropertyChanged(nameof(LogsIntro));
    }
}
