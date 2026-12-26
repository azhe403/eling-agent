using System;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The log file format of one instance. Made anew for every instance Settings shows.</summary>
public sealed class LogSettingsViewModel : ViewModelBase
{
    private readonly ElingApiClient _api;
    private readonly ILogger _logger;
    private string _format = "";
    private bool _isBusy;
    private int _version;

    public LogSettingsViewModel(ElingApiClient api, ILogger logger)
    {
        _api = api;
        _logger = logger;
    }

    /// <summary>"text", "jsonl", or empty until the backend answered.</summary>
    public string Format
    {
        get => _format;
        private set
        {
            this.RaiseAndSetIfChanged(ref _format, value);
            this.RaisePropertyChanged(nameof(IsText));
            this.RaisePropertyChanged(nameof(IsJsonl));
        }
    }

    public bool IsText => Format == "text";
    public bool IsJsonl => Format == "jsonl";
    public ControlMessage Message { get; } = new();

    public async Task LoadAsync()
    {
        var version = ++_version;
        var config = await _api.GetLogConfigAsync();
        if (version != _version) return;
        if (config is null)
        {
            Message.Error("Could not read the log format: Eling on this instance did not answer.");
            return;
        }

        Message.Clear();
        Format = Normalize(config.Format);
    }

    public Task UseText() => SetAsync("text");

    public Task UseJsonl() => SetAsync("jsonl");

    /// <summary>Applies at once and goes back when the backend refuses.</summary>
    private async Task SetAsync(string next)
    {
        if (next == Format || _isBusy) return;
        _isBusy = true;
        _version++;
        var previous = Format;
        Format = next;
        Message.Clear();
        try
        {
            var updated = await _api.UpdateLogConfigAsync(next);
            if (updated is null)
            {
                Format = previous;
                Message.Error("The log format was not saved.");
                return;
            }

            Format = Normalize(updated.Format);
            _logger.LogInformation("Log format set to {Format}", Format);
            Message.Info("Saved. This host switched at once; running MCP sessions keep their format until they end.");
        }
        finally
        {
            _isBusy = false;
        }
    }

    private static string Normalize(string? format) =>
        string.Equals(format, "jsonl", StringComparison.OrdinalIgnoreCase) ? "jsonl" : "text";
}
