using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// Installing Claude Code. The backend does it on its own machine; this starts it and follows it
/// while Settings is on screen.
/// </summary>
public sealed class ClaudeInstallViewModel : ViewModelBase
{
    /// <summary>For a backend that cannot install it.</summary>
    private readonly IReadOnlyList<SetupCommand> _officialCommands =
    [
        new("Linux or macOS", "curl -fsSL https://claude.ai/install.sh | bash"),
        new("Windows (PowerShell)", "irm https://claude.ai/install.ps1 | iex")
    ];

    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private readonly Func<Task> _pollDelay;
    private readonly Func<string, Task> _onEnded;

    /// <summary>Counts starts, so an answer from before one is not taken for its result.</summary>
    private int _starts;
    private bool _isShown;
    private bool _isStarting;
    private bool _isFollowing;
    private bool _isRunning;
    private bool _hasFailed;
    private bool _isUnsupported;
    private bool _isShowingDetails;
    private string _instanceName = "";
    private string _progress = "";
    private string _output = "";

    /// <param name="onEnded">Runs when an installation that was followed ended, with what to say about it, or empty when that is unknown.</param>
    internal ClaudeInstallViewModel(ElingApiClient api, ILogger logger, Func<Task> pollDelay, Func<string, Task> onEnded)
    {
        _api = api;
        _logger = logger;
        _pollDelay = pollDelay;
        _onEnded = onEnded;
    }

    /// <summary>A hidden page asks nothing; opening it again picks up where the installation is.</summary>
    public bool IsShown
    {
        get => _isShown;
        set
        {
            if (_isShown == value) return;
            _isShown = value;
            if (value) _ = FollowAsync();
        }
    }

    public string InstanceName
    {
        get => _instanceName;
        set
        {
            _instanceName = value;
            this.RaisePropertyChanged(nameof(HintText));
        }
    }

    private string Place => InstanceName.Length > 0 ? InstanceName : "this instance";

    public string HintText => _isUnsupported ? $"Eling on {Place} is too old to install it. Run the command for that machine there, then check again."
        : !IsRunning ? $"Installs Claude Code on {Place}"
        : _progress.Length > 0 ? _progress
        : $"Installing Claude Code on {Place}…";

    public bool IsRunning => _isRunning;
    public bool CanStart => !_isRunning && !_isUnsupported;
    public string ButtonText => _hasFailed ? "Try again" : "Install";

    /// <summary>Why it failed.</summary>
    public ControlMessage Message { get; } = new();

    /// <summary>The last part of what the installer printed.</summary>
    public string Output => _output;
    public bool HasOutput => _output.Length > 0;
    public bool IsOutputShown => HasOutput && _isShowingDetails;
    public string DetailsLabel => _isShowingDetails ? "Hide details" : "Show details";

    public IReadOnlyList<SetupCommand> Commands => _isUnsupported ? _officialCommands : [];

    public void ToggleDetails()
    {
        _isShowingDetails = !_isShowingDetails;
        RaiseAll();
    }

    public async Task Start()
    {
        if (_isStarting || !CanStart) return;
        _isStarting = true;
        _starts++;
        _isRunning = true;
        _hasFailed = false;
        _progress = "";
        _output = "";
        Message.Clear();
        RaiseAll();
        try
        {
            var result = await _api.StartClaudeInstallAsync();
            if (result.Value is { } state)
            {
                await ApplyAsync(state);
            }
            else
            {
                _isRunning = false;
                _isUnsupported = result.Failure == ApiFailure.Unsupported;
                _hasFailed = !_isUnsupported;
                if (_hasFailed) Message.Error($"Could not start the installation: {result.Error}");
                RaiseAll();
            }
        }
        finally
        {
            _isStarting = false;
        }

        await FollowAsync();
    }

    /// <summary>Asks once, and follows an installation that runs, also one that another desktop started.</summary>
    internal async Task RefreshAsync()
    {
        if (_isStarting) return;
        await AskAsync();
        await FollowAsync();
    }

    private async Task FollowAsync()
    {
        if (_isFollowing || _isStarting) return;
        _isFollowing = true;
        try
        {
            while (_isRunning && _isShown)
            {
                await _pollDelay();
                if (_isShown) await AskAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Following the installation of Claude Code stopped");
        }
        finally
        {
            _isFollowing = false;
        }
    }

    private async Task AskAsync()
    {
        var starts = _starts;
        var result = await _api.GetClaudeInstallAsync();
        if (starts != _starts || _isStarting) return;
        if (result.Value is { } state)
        {
            _isUnsupported = false;
            await ApplyAsync(state);
            return;
        }

        if (result.Failure == ApiFailure.Unsupported)
        {
            _isUnsupported = true;
            _isRunning = false;
            _hasFailed = false;
            Message.Clear();
        }
        else if (_isRunning)
        {
            // The installation does not depend on this connection, so the next look can work again.
            Message.Error($"Could not read the progress: {result.Error}");
        }

        RaiseAll();
    }

    private async Task ApplyAsync(ClaudeInstallDto state)
    {
        var wasRunning = _isRunning;
        _isRunning = state.State == "running";
        _hasFailed = state.State == "failed";
        _progress = _isRunning ? state.Message ?? "" : "";
        _output = state.State is "running" or "failed" ? (state.Output ?? "").Trim() : "";
        Message.Clear();
        if (_hasFailed)
        {
            Message.Error(state.Message is { Length: > 0 } reason ? reason : "The installation did not work.");
        }
        else if (wasRunning && state.State is not ("running" or "succeeded"))
        {
            // The backend forgets an installation when it restarts.
            Message.Error($"Eling on {Place} was restarted, so the result of the installation is not known.");
        }

        RaiseAll();
        if (!wasRunning || _isRunning || _hasFailed) return;
        await _onEnded(state.State != "succeeded" ? ""
            : state.Message is { Length: > 0 } message ? message
            : "Claude Code was installed.");
    }

    private void RaiseAll()
    {
        this.RaisePropertyChanged(nameof(HintText));
        this.RaisePropertyChanged(nameof(IsRunning));
        this.RaisePropertyChanged(nameof(CanStart));
        this.RaisePropertyChanged(nameof(ButtonText));
        this.RaisePropertyChanged(nameof(Output));
        this.RaisePropertyChanged(nameof(HasOutput));
        this.RaisePropertyChanged(nameof(IsOutputShown));
        this.RaisePropertyChanged(nameof(DetailsLabel));
        this.RaisePropertyChanged(nameof(Commands));
    }
}
