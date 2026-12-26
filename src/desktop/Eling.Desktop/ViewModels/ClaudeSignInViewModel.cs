using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// Signing in to Claude Code: a button that runs its own sign-in in the user's terminal, or the command
/// itself when the instance is on another machine or no terminal opens. Eling reads nothing back.
/// </summary>
public sealed class ClaudeSignInViewModel : ViewModelBase
{
    private readonly ITerminalLauncher? _terminal;
    private readonly bool _isOnThisComputer;
    private bool _isNeeded;
    private string _program = "";
    private bool _isStarting;
    private bool _isWaiting;
    private bool _hasFailed;
    private IReadOnlyList<SetupCommand> _commands = [];

    public ClaudeSignInViewModel(ITerminalLauncher? terminal, bool isOnThisComputer)
    {
        _terminal = terminal;
        _isOnThisComputer = isOnThisComputer && terminal is not null;
    }

    public bool CanRun => _isNeeded && _isOnThisComputer;

    /// <summary>The button was used, and the status is not fine yet.</summary>
    public bool IsWaiting
    {
        get => _isWaiting;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isWaiting, value);
            this.RaisePropertyChanged(nameof(TerminalText));
        }
    }

    public string TerminalText => IsWaiting ? "Waiting for the terminal…" : "Opens a terminal on this computer";

    /// <summary>What the user can run instead of the button.</summary>
    public IReadOnlyList<SetupCommand> Commands { get => _commands; private set => this.RaiseAndSetIfChanged(ref _commands, value); }

    /// <summary>Why no terminal opened.</summary>
    public ControlMessage Problem { get; } = new();

    /// <summary>Follows the status of the provider. Null, for a provider that is turned off, needs nothing.</summary>
    internal void Update(ChatProviderStatusDto? status)
    {
        var isNeeded = status?.State == "not_signed_in";
        var program = isNeeded ? status?.Path ?? "" : "";
        if (isNeeded != _isNeeded || program != _program)
        {
            _isNeeded = isNeeded;
            _program = program;
            _hasFailed = false;
            Problem.Clear();
            ShowCommand();
            this.RaisePropertyChanged(nameof(CanRun));
        }

        // A check that failed says nothing about the sign-in, so the waiting goes on.
        if (status is null or { State: "ok" or "not_configured" or "not_installed" }) IsWaiting = false;
    }

    public async Task Run()
    {
        if (!CanRun || _isStarting || _terminal is null) return;
        _isStarting = true;
        _hasFailed = false;
        Problem.Clear();
        ShowCommand();
        IsWaiting = true;
        var program = _program;
        try
        {
            // The path comes from the backend, which can be on another computer behind a tunnel.
            var failure = ClaudeSignInScript.IsProgramPath(program) && File.Exists(program)
                ? await _terminal.StartAsync(ClaudeSignInScript.Create(program, OperatingSystem.IsWindows()))
                : "The claude program of this instance is not on this computer.";
            if (failure is null) return;
            IsWaiting = false;
            if (!_isNeeded || program != _program) return;
            _hasFailed = true;
            Problem.Error($"{failure} Run this command in a terminal on the machine this instance runs on, then check again.");
            ShowCommand();
        }
        finally
        {
            _isStarting = false;
        }
    }

    private void ShowCommand() => Commands = !_isNeeded || (_isOnThisComputer && !_hasFailed) ? [] :
    [
        new SetupCommand("", _program.Length == 0
            ? "claude auth login"
            : ClaudeSignInScript.Command(_program, ClaudeSignInScript.IsWindowsPath(_program)))
    ];
}
