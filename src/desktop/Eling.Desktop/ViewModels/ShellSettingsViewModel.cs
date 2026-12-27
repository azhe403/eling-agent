using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Shell page: whether and where agents may run commands on the backend's machine.
/// Every change is saved at once. The dashboard's page is the reference.
/// </summary>
public sealed class ShellSettingsViewModel : ViewModelBase
{
    private readonly ElingApiClient _api;
    private readonly ILogger<ShellSettingsViewModel> _logger;
    private ShellConfigDto? _config;
    private bool _isBusy;
    private bool _isBrowsing;
    private string _timeoutText = "";
    private string _outputText = "";
    private string _newDirectory = "";
    private string _newCommand = "";

    public ShellSettingsViewModel(
        ElingApiClient api,
        HostBrowseViewModel browser,
        ILogger<ShellSettingsViewModel> logger)
    {
        _api = api;
        _logger = logger;
        Browser = browser;
    }

    /// <summary>Lists folders on the backend's machine, which may not be this one.</summary>
    public HostBrowseViewModel Browser { get; }

    public ObservableCollection<ShellRuleRow> Directories { get; } = [];
    public ObservableCollection<ShellRuleRow> Commands { get; } = [];

    public ControlMessage PageMessage { get; } = new();
    public ControlMessage SwitchMessage { get; } = new();
    public ControlMessage LimitMessage { get; } = new();
    public ControlMessage DirectoryMessage { get; } = new();
    public ControlMessage CommandMessage { get; } = new();

    public bool HasConfig => _config is not null;
    public bool IsEnabled => _config?.Enabled == true;
    public bool IsRestricted => _config?.RestrictToAllowedDirectories != false;
    public bool IsRootGuarded => _config?.RootGuardrail == true;
    public bool HasNoDirectories => Directories.Count == 0;
    public bool HasNoCommands => Commands.Count == 0;

    public string RestrictionText => IsRestricted
        ? "Commands run only inside the working directory and the allowed directories below."
        : "Off: commands may run in any directory the backend can reach.";

    /// <summary>No change can be started while one is being saved.</summary>
    public bool IsReady => !_isBusy;

    public bool IsBrowsing { get => _isBrowsing; private set => this.RaiseAndSetIfChanged(ref _isBrowsing, value); }
    public string TimeoutText { get => _timeoutText; set => this.RaiseAndSetIfChanged(ref _timeoutText, value); }
    public string OutputText { get => _outputText; set => this.RaiseAndSetIfChanged(ref _outputText, value); }
    public string NewDirectory { get => _newDirectory; set => this.RaiseAndSetIfChanged(ref _newDirectory, value); }
    public string NewCommand { get => _newCommand; set => this.RaiseAndSetIfChanged(ref _newCommand, value); }

    public async Task LoadAsync()
    {
        if (_isBusy) return;
        var result = await _api.GetShellConfigAsync();
        if (_isBusy) return;
        if (result.Value is not { } config)
        {
            PageMessage.Error($"Could not read the shell settings. {ReasonOf(result)}");
            return;
        }

        foreach (var message in new[] { PageMessage, SwitchMessage, LimitMessage, DirectoryMessage, CommandMessage }) message.Clear();
        Show(config);
    }

    public Task ToggleEnabled() =>
        ChangeAsync(SwitchMessage, config => config with { Enabled = !IsEnabled });

    public Task ToggleRestricted() =>
        ChangeAsync(SwitchMessage, config => config with { RestrictToAllowedDirectories = !IsRestricted });

    public Task ToggleRootGuard() =>
        ChangeAsync(SwitchMessage, config => config with { RootGuardrail = !IsRootGuarded });

    /// <summary>Called when a number box is left, or with Enter.</summary>
    public async Task SaveLimitsAsync()
    {
        if (_config is not { } config || _isBusy) return;
        if (Parse(TimeoutText) is not { } timeout || Parse(OutputText) is not { } output)
        {
            LimitMessage.Error("Enter whole numbers of at least 1.");
            return;
        }

        LimitMessage.Clear();
        if (timeout == config.DefaultTimeoutSeconds && output == config.MaxOutputBytes) return;
        // Only the numbers say so: a switch or a list already shows the change itself, and a line that
        // appears moves everything below it away from the pointer.
        if (await ChangeAsync(LimitMessage, latest => latest with { DefaultTimeoutSeconds = timeout, MaxOutputBytes = output })) LimitMessage.Info("Saved.");
    }

    public async Task AddDirectory()
    {
        if (await AddDirectoryAsync(NewDirectory)) NewDirectory = "";
    }

    public async Task AddCommand()
    {
        var pattern = NewCommand.Trim();
        if (pattern.Length == 0) return;
        if (Commands.Any(row => row.Text.Equals(pattern, StringComparison.OrdinalIgnoreCase)))
        {
            CommandMessage.Error($"{pattern} is already in the list.");
            return;
        }

        var rule = new ShellCommandRuleDto { Pattern = pattern, CreatedAt = DateTimeOffset.UtcNow };
        if (await ChangeAsync(CommandMessage, config => config with { BlockedCommands = [.. config.BlockedCommands, rule] })) NewCommand = "";
    }

    public async Task Browse()
    {
        IsBrowsing = true;
        await Browser.LoadInitialAsync();
    }

    /// <summary>The folder picker was closed, with the chosen folder or without one.</summary>
    public async Task OnBrowseClosedAsync(string? path)
    {
        IsBrowsing = false;
        if (path is not null) await AddDirectoryAsync(path);
    }

    private async Task<bool> AddDirectoryAsync(string text)
    {
        var path = text.Trim();
        if (path.Length == 0) return false;
        if (Directories.Any(row => row.Text == path))
        {
            DirectoryMessage.Error($"{path} is already in the list.");
            return false;
        }

        var rule = new ShellDirectoryRuleDto { Path = path, CreatedAt = DateTimeOffset.UtcNow };
        return await ChangeAsync(DirectoryMessage, config => config with { AllowedDirectories = [.. config.AllowedDirectories, rule] });
    }

    /// <summary>
    /// Applies a change to what is stored right now, not to what this page read earlier: saving
    /// replaces everything, and the dashboard or an agent may have changed it meanwhile.
    /// </summary>
    private async Task<bool> ChangeAsync(ControlMessage message, Func<ShellConfigDto, ShellConfigDto> change)
    {
        if (_isBusy) return false;
        SetBusy(true);
        message.Clear();
        try
        {
            var latest = await _api.GetShellConfigAsync();
            var result = latest.Value is { } config ? await _api.SaveShellConfigAsync(change(config)) : latest;
            if (result.Value is { } saved)
            {
                Show(saved);
                _logger.LogInformation("Shell settings saved; running commands is {State}", saved.Enabled ? "on" : "off");
                return true;
            }

            if (_config is { } shown) Show(latest.Value ?? shown);
            message.Error($"Not saved. {ReasonOf(result)}");
            return false;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy)
    {
        _isBusy = isBusy;
        this.RaisePropertyChanged(nameof(IsReady));
    }

    private void Show(ShellConfigDto config)
    {
        _config = config;
        TimeoutText = config.DefaultTimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        OutputText = config.MaxOutputBytes.ToString(CultureInfo.InvariantCulture);
        Replace(Directories, config.AllowedDirectories.Select(rule =>
            new ShellRuleRow(rule.Path, rule.Enabled, rule.CreatedAt, SetDirectoryAsync, DeleteDirectoryAsync)));
        Replace(Commands, config.BlockedCommands.Select(rule =>
            new ShellRuleRow(rule.Pattern, rule.Enabled, rule.CreatedAt, SetCommandAsync, DeleteCommandAsync)));
        this.RaisePropertyChanged(nameof(HasConfig));
        this.RaisePropertyChanged(nameof(IsEnabled));
        this.RaisePropertyChanged(nameof(IsRestricted));
        this.RaisePropertyChanged(nameof(RestrictionText));
        this.RaisePropertyChanged(nameof(IsRootGuarded));
        this.RaisePropertyChanged(nameof(HasNoDirectories));
        this.RaisePropertyChanged(nameof(HasNoCommands));
    }

    private Task SetDirectoryAsync(string path, bool isEnabled) =>
        ChangeAsync(DirectoryMessage, config => config with
        {
            AllowedDirectories = [.. config.AllowedDirectories.Select(rule => rule.Path == path ? rule with { Enabled = isEnabled } : rule)]
        });

    private Task DeleteDirectoryAsync(string path) =>
        ChangeAsync(DirectoryMessage, config => config with { AllowedDirectories = [.. config.AllowedDirectories.Where(rule => rule.Path != path)] });

    private Task SetCommandAsync(string pattern, bool isEnabled) =>
        ChangeAsync(CommandMessage, config => config with
        {
            BlockedCommands = [.. config.BlockedCommands.Select(rule => rule.Pattern == pattern ? rule with { Enabled = isEnabled } : rule)]
        });

    private Task DeleteCommandAsync(string pattern) =>
        ChangeAsync(CommandMessage, config => config with { BlockedCommands = [.. config.BlockedCommands.Where(rule => rule.Pattern != pattern)] });

    private static void Replace(ObservableCollection<ShellRuleRow> rows, IEnumerable<ShellRuleRow> next)
    {
        rows.Clear();
        foreach (var row in next) rows.Add(row);
    }

    private static int? Parse(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= 1 ? value : null;

    private static string ReasonOf(ApiResult<ShellConfigDto> result) =>
        result.Failure is ApiFailure.Unsupported or ApiFailure.NotFound ? "Eling on this instance is too old for this page." : result.Error;
}
