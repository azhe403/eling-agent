using System;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>Settings, Updates: the backend installs the update itself; the page starts it and follows it.</summary>
public sealed class UpdateViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private readonly TimeSpan _pollDelay;
    private readonly CancellationTokenSource _disposeSource = new();
    private UpdateStatusDto? _statusDto;
    private UpdateInstallDto? _installDto;
    private bool _isChecking;
    private bool _isInstallAsked;
    private bool _isStarting;
    private bool _isWaitingForBackend;
    private Task? _followTask;

    public UpdateViewModel(ElingApiClient api, ILogger logger, TimeSpan? pollDelay = null)
    {
        _api = api;
        _logger = logger;
        _pollDelay = pollDelay ?? TimeSpan.FromSeconds(1);
    }

    public bool IsLoaded => _statusDto is not null;
    public bool IsRunning => _installDto?.Running == true;
    public bool IsFailed => _installDto?.Phase == "failed" || _installDto?.Result?.Status == "failed";
    public bool IsRestartRequired => _statusDto?.RestartRequired == true;
    public bool IsUpdateAvailable => _statusDto?.UpdateAvailable == true;
    public bool IsUnsupported => _statusDto is { InstallSupported: false };
    public string TitleText => IsFailed ? "Eling update failed"
        : IsRunning ? "Installing Eling update"
        : IsUpdateAvailable ? "Eling update available"
        : IsRestartRequired ? "Eling update installed"
        : IsLoaded ? "Eling is up to date" : "Eling updates";
    public string Installed => _statusDto?.InstalledVersion ?? _statusDto?.CurrentVersion ?? "unknown";
    public string Latest => _statusDto?.LatestVersion ?? _installDto?.Result?.LatestVersion ?? "unknown";
    public string VersionText => $"installed {Installed} · latest {Latest}";
    public string ReleaseUrl => _statusDto?.ReleaseUrl ?? "";
    public bool HasReleaseUrl => ReleaseUrl.Length > 0;
    public int Percent => Math.Clamp(_installDto?.Percent ?? 0, 0, 100);
    public string ProgressText => IsWaitingForBackend ? "Waiting for Eling to come back…" : $"{_installDto?.Message ?? "Installing…"} {Percent}%";

    public string ResultText
    {
        get
        {
            if (IsRunning) return "";
            if (_installDto?.Result is { } result) return $"{result.Message} {result.NextStep}".Trim();
            if (IsFailed) return _installDto?.Message ?? "";
            if (IsRestartRequired && _statusDto?.LastUpdate is { } last)
            {
                var staged = last.Status == "staged" ? " (staged, applied at the next startup)" : "";
                return $"Updated from {last.FromVersion} to {last.InstalledVersion}{staged}. Restart the agent host (or reconnect the eling MCP server) to run the new binary.";
            }

            return "";
        }
    }

    public bool HasResult => ResultText.Length > 0;
    public bool CanInstall => IsUpdateAvailable && !IsRunning && !IsUnsupported && !_isStarting;
    public bool CanCheck => !IsChecking && !IsRunning;
    public bool IsChecking { get => _isChecking; private set { this.RaiseAndSetIfChanged(ref _isChecking, value); this.RaisePropertyChanged(nameof(CanCheck)); } }
    public bool IsWaitingForBackend => _isWaitingForBackend;

    /// <summary>The user chose Install and has to confirm it.</summary>
    public bool IsInstallAsked { get => _isInstallAsked; private set => this.RaiseAndSetIfChanged(ref _isInstallAsked, value); }
    public string InstallQuestion => $"Install Eling {Latest}?";
    public ControlMessage Message { get; } = new();

    public async Task LoadAsync()
    {
        var result = await _api.GetUpdateStatusAsync();
        if (result.Value is { } status)
        {
            Message.Clear();
            Show(status);
            return;
        }

        Message.Error(result.Failure is ApiFailure.Unsupported or ApiFailure.NotFound
            ? "Eling on this instance is too old to update from here."
            : $"Could not read the update status. {result.Error}");
    }

    public async Task CheckAsync()
    {
        if (!CanCheck) return;
        IsChecking = true;
        Message.Clear();
        var result = await _api.CheckForUpdateAsync();
        if (result.Value is { } status) Show(status);
        else Message.Error($"The update check failed. {result.Error}");
        IsChecking = false;
    }

    public void AskInstall()
    {
        if (CanInstall) IsInstallAsked = true;
    }

    public void CancelInstall() => IsInstallAsked = false;

    public async Task InstallAsync()
    {
        if (!IsInstallAsked || _isStarting) return;
        IsInstallAsked = false;
        _isStarting = true;
        Message.Clear();
        var result = await _api.StartUpdateInstallAsync();
        _isStarting = false;
        if (result.Value is { } state)
        {
            ShowInstall(state);
        }
        else if (result.Failure == ApiFailure.Conflict)
        {
            // Another run owns the slot: follow it.
            ShowInstall(new UpdateInstallDto("checking", 0, "An update is already running.", true, null));
        }
        else
        {
            Message.Error($"The install could not be started. {result.Error}");
            ShowInstall(_installDto);
            return;
        }

        await FollowAsync();
    }

    /// <summary>Polls a running install to its end. Safe to call while it is already followed.</summary>
    public Task FollowAsync()
    {
        if (!IsRunning) return Task.CompletedTask;
        if (_followTask is not { IsCompleted: false }) _followTask = PollAsync();
        return _followTask;
    }

    public void Dispose()
    {
        _disposeSource.Cancel();
        _disposeSource.Dispose();
    }

    private async Task PollAsync()
    {
        var token = _disposeSource.Token;
        var wasUnreachable = false;
        try
        {
            while (IsRunning)
            {
                await Task.Delay(_pollDelay, token);
                var result = await _api.GetUpdateInstallAsync(token);
                if (result.Failure == ApiFailure.Unreachable)
                {
                    wasUnreachable = true;
                    SetWaiting(true);
                    continue;
                }

                SetWaiting(false);
                if (result.Value is not { } state)
                {
                    Message.Error($"Lost track of the install. {result.Error}");
                    return;
                }

                ShowInstall(state);
            }

            var last = _installDto;
            await LoadAsync();
            // A restarted backend has forgotten the run.
            if (wasUnreachable && last is { Phase: "idle", Result: null })
            {
                Message.Info("Eling restarted during the update. The versions above show what is installed now.");
            }
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogDebug(ex, "Stopped following the update");
        }
    }

    private void SetWaiting(bool isWaiting)
    {
        _isWaitingForBackend = isWaiting;
        this.RaisePropertyChanged(string.Empty);
    }

    private void Show(UpdateStatusDto status)
    {
        _statusDto = status;
        ShowInstall(status.Install);
    }

    private void ShowInstall(UpdateInstallDto? install)
    {
        _installDto = install;
        this.RaisePropertyChanged(string.Empty);
    }
}
