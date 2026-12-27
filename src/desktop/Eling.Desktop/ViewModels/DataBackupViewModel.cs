using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>Settings, Data backup: the backend mirrors Apiker and global memories into a git repository.</summary>
public sealed class DataBackupViewModel : ViewModelBase, IDisposable
{
    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private readonly TimeSpan _retryDelay;
    private readonly CancellationTokenSource _disposeSource = new();
    private DataBackupStatusDto? _statusDto;
    private string _remoteUrlText = "";
    private string _tokenText = "";
    private string _debounceText = "30";
    private bool _isAutomatic = true;
    private bool _isSaving;
    private bool _isSyncing;
    private bool _isRestoring;
    private bool _isRestoreAsked;
    private bool _isLogShown;
    private bool _isPruneChosen;
    private bool _isWaitingForBackend;
    private string _restoreReportText = "";
    private IReadOnlyList<BackupCommitDto> _commitList = [];
    private IReadOnlyList<BackupDeletionDto> _pendingDeletionList = [];

    public DataBackupViewModel(ElingApiClient api, ILogger logger, TimeSpan? retryDelay = null)
    {
        _api = api;
        _logger = logger;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(2);
    }

    public string RemoteUrl { get => _remoteUrlText; set => this.RaiseAndSetIfChanged(ref _remoteUrlText, value); }
    public string Token { get => _tokenText; set => this.RaiseAndSetIfChanged(ref _tokenText, value); }
    public string DebounceSeconds { get => _debounceText; set => this.RaiseAndSetIfChanged(ref _debounceText, value); }
    public bool IsAutomatic { get => _isAutomatic; set => this.RaiseAndSetIfChanged(ref _isAutomatic, value); }

    public void ToggleAutomatic() => IsAutomatic = !IsAutomatic;

    public void TogglePrune() => IsPruneChosen = !IsPruneChosen;

    public bool IsLoaded => _statusDto is not null;
    public bool IsConfigured => _statusDto?.Settings.IsConfigured ?? false;
    public bool IsTokenFromEnvironment => _statusDto?.Settings.TokenFromEnvironment ?? false;
    public string TokenHint => _statusDto?.Settings.HasToken == true ? "Stored - leave blank to keep" : "Token with repo access";
    public string MirrorDirectory => _statusDto?.Settings.MirrorDirectory ?? "";
    public bool IsFailed => IsConfigured && _statusDto?.LastRun.LastSucceeded == false;
    public bool IsInSync => IsConfigured && _statusDto?.LastRun.LastSucceeded == true;
    public string StateText => !IsConfigured ? "not configured" : IsFailed ? "last sync failed" : IsInSync ? "in sync" : "ready";
    public string LastSyncText => _statusDto?.LastRun.LastSyncAt is { } at ? at.ToLocalTime().ToString("G", CultureInfo.CurrentCulture) : "Never";
    public string LastErrorText => _statusDto?.LastRun.LastError is { Length: > 0 } error ? $"Last error: {error}" : "";
    public bool HasLastError => LastErrorText.Length > 0;
    public string LatestCommitText => _commitList.Count > 0 ? $"{_commitList[0].Subject} · {_commitList[0].CommittedAt.ToLocalTime():g}" : "none yet";

    public IReadOnlyList<BackupCommitDto> Commits => _commitList;
    public bool HasNoCommits => _commitList.Count == 0;
    public bool IsLogShown { get => _isLogShown; private set => this.RaiseAndSetIfChanged(ref _isLogShown, value); }

    public IReadOnlyList<BackupDeletionDto> PendingDeletions => _pendingDeletionList;
    public bool HasPendingDeletions => _pendingDeletionList.Count > 0;

    public bool IsSaving { get => _isSaving; private set => this.RaiseAndSetIfChanged(ref _isSaving, value); }
    public bool IsSyncing { get => _isSyncing; private set => this.RaiseAndSetIfChanged(ref _isSyncing, value); }
    public bool IsRestoring
    {
        get => _isRestoring;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isRestoring, value);
            this.RaisePropertyChanged(nameof(IsBusy));
        }
    }

    /// <summary>The backend did not answer a restore, and the page waits for it to come back.</summary>
    public bool IsWaitingForBackend
    {
        get => _isWaitingForBackend;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isWaitingForBackend, value);
            this.RaisePropertyChanged(nameof(IsBusy));
        }
    }

    public bool IsBusy => IsRestoring || IsWaitingForBackend;
    public bool IsRestoreAsked { get => _isRestoreAsked; private set => this.RaiseAndSetIfChanged(ref _isRestoreAsked, value); }

    public bool IsPruneChosen
    {
        get => _isPruneChosen;
        set
        {
            this.RaiseAndSetIfChanged(ref _isPruneChosen, value);
            this.RaisePropertyChanged(nameof(RestoreActionText));
        }
    }

    public string RestoreActionText => IsPruneChosen ? "Restore and prune" : "Restore";
    public string RestoreReportText
    {
        get => _restoreReportText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _restoreReportText, value);
            this.RaisePropertyChanged(nameof(HasRestoreReport));
        }
    }

    public bool HasRestoreReport => RestoreReportText.Length > 0;
    public ControlMessage Message { get; } = new();

    /// <summary>Reads the status. A field the user changed keeps what was typed.</summary>
    public async Task<bool> LoadAsync()
    {
        var result = await _api.GetDataBackupStatusAsync();
        if (result.Value is not { } status)
        {
            Message.Error(result.Failure is ApiFailure.Unsupported or ApiFailure.NotFound
                ? "Eling on this instance is too old for data backup."
                : $"Could not read the backup settings. {result.Error}");
            return false;
        }

        Show(status);
        return true;
    }

    public async Task SaveAsync()
    {
        if (IsSaving || !IsLoaded) return;
        IsSaving = true;
        Message.Clear();
        var debounce = int.TryParse(DebounceSeconds, out var seconds) && seconds > 0 ? seconds : 30;
        var result = await _api.SaveDataBackupConfigAsync(RemoteUrl, Token.Length > 0 ? Token : null, IsAutomatic, debounce);
        if (result.IsSuccess)
        {
            Token = "";
            _statusDto = null;
            await LoadAsync();
            Message.Info("Backup settings saved.");
        }
        else
        {
            Message.Error($"Not saved. {result.Error}");
        }

        IsSaving = false;
    }

    public Task BackupNowAsync() => SyncAsync(confirmDeletions: false);

    public Task ConfirmDeletionsAsync() => SyncAsync(confirmDeletions: true);

    /// <summary>Asks before a restore, with the prune choice off.</summary>
    public void AskRestore()
    {
        ShowPending([]);
        IsPruneChosen = false;
        RestoreReportText = "";
        IsRestoreAsked = true;
    }

    public void CancelRestore() => IsRestoreAsked = false;

    public void CancelDeletions() => ShowPending([]);

    public async Task RestoreAsync()
    {
        if (IsBusy || !IsRestoreAsked) return;
        IsRestoring = true;
        Message.Clear();
        RestoreReportText = "";
        var result = await _api.RestoreDataBackupAsync(IsPruneChosen);
        IsRestoring = false;
        if (result.Failure == ApiFailure.Unreachable)
        {
            await WaitForBackendAsync();
            return;
        }

        if (result.Value is not { } report)
        {
            Message.Error($"Restore failed. {result.Error}");
            return;
        }

        IsRestoreAsked = false;
        RestoreReportText = Describe(report);
        await LoadAsync();
        if (!report.Ok) Message.Error(report.Error ?? "Restore failed.");
        else Message.Info($"Restore finished: {report.Imported.Values.Sum()} imported, {report.Pruned.Values.Sum()} pruned, {report.Conflicts.Count} conflict(s).");
    }

    public async Task ToggleLogAsync()
    {
        IsLogShown = !IsLogShown;
        if (!IsLogShown) return;
        var result = await _api.GetDataBackupLogAsync();
        if (result.Value is { } commits) ShowCommits(commits);
        else Message.Error($"Could not read the backup history. {result.Error}");
    }

    public void Dispose()
    {
        _disposeSource.Cancel();
        _disposeSource.Dispose();
    }

    private async Task WaitForBackendAsync()
    {
        IsWaitingForBackend = true;
        Message.Error("Eling did not answer the restore. Waiting for it to come back…");
        var token = _disposeSource.Token;
        try
        {
            ApiResult<DataBackupStatusDto> result;
            do
            {
                await Task.Delay(_retryDelay, token);
                result = await _api.GetDataBackupStatusAsync(token);
            }
            while (result.Failure == ApiFailure.Unreachable);

            if (result.Value is { } status) Show(status);
            Message.Error("Eling is back, but the result of the restore is unknown. Run it again: items that are already here are not imported twice.");
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogDebug(ex, "Stopped waiting for the backend after a restore");
        }

        IsWaitingForBackend = false;
    }

    private async Task SyncAsync(bool confirmDeletions)
    {
        if (IsSyncing || !IsConfigured) return;
        IsSyncing = true;
        Message.Clear();
        var result = await _api.RunDataBackupAsync(confirmDeletions);
        if (result.Value is { } report)
        {
            ShowPending(report.PendingDeletions ?? []);
            await LoadAsync();
            if (!report.Ok) Message.Error(report.Error ?? "Backup failed.");
            else Message.Info(report.Changed
                ? $"Backup pushed: {report.Written} file(s) written, {report.Deleted} removed."
                : "Backup is already up to date; nothing to push.");
        }
        else
        {
            Message.Error($"Backup failed. {result.Error}");
        }

        IsSyncing = false;
    }

    private void Show(DataBackupStatusDto status)
    {
        var shown = _statusDto?.Settings;
        _statusDto = status;
        var next = status.Settings;
        if (shown is null || RemoteUrl == shown.RemoteUrl) RemoteUrl = next.RemoteUrl;
        if (shown is null || DebounceSeconds == Text(shown.DebounceSeconds)) DebounceSeconds = Text(next.DebounceSeconds);
        if (shown is null || IsAutomatic == shown.Enabled) IsAutomatic = next.Enabled;
        ShowCommits(status.Commits);
        this.RaisePropertyChanged(string.Empty);

        static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    private void ShowCommits(IReadOnlyList<BackupCommitDto> commits)
    {
        _commitList = commits;
        this.RaisePropertyChanged(nameof(Commits));
        this.RaisePropertyChanged(nameof(HasNoCommits));
        this.RaisePropertyChanged(nameof(LatestCommitText));
    }

    private void ShowPending(IReadOnlyList<BackupDeletionDto> pending)
    {
        _pendingDeletionList = pending;
        this.RaisePropertyChanged(nameof(PendingDeletions));
        this.RaisePropertyChanged(nameof(HasPendingDeletions));
    }

    private static string Describe(DataBackupRestoreDto report)
    {
        var lines = new List<string> { $"{report.Imported.Values.Sum()} imported · {report.Pruned.Values.Sum()} pruned · {report.Identical} already identical" };
        lines.AddRange(report.Imported.Where(pair => pair.Value > 0).Select(pair => $"imported {pair.Value} {pair.Key.Replace("apiker-", "")}"));
        lines.AddRange(report.Conflicts.Select(conflict => $"conflict ({conflict.Kind.Replace("apiker-", "")}): {conflict.Label} - local value kept"));
        lines.AddRange(report.Errors);
        return string.Join('\n', lines);
    }
}
