using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

public class SettingsViewModel : ViewModelBase
{
    private readonly Func<ElingApiClient?> _activeApi;
    private readonly DesktopSettingsStore _settings;
    private readonly ILogger<SettingsViewModel> _logger;

    private string _providerBaseUrl = "";
    private string _apiKey = "";
    private string _selectedModel = "";
    private string _statusText = "";
    private bool _isBusy;
    private string _logFormat = "text";
    private string _logFormatMessage = "";
    private bool _logFormatMessageIsError;
    private bool _isLogFormatBusy;
    private bool _closeToTray;
    private InstanceRowViewModel? _selectedInstance;
    private InstanceRowViewModel? _removePending;

    public string ProviderBaseUrl { get => _providerBaseUrl; set => this.RaiseAndSetIfChanged(ref _providerBaseUrl, value); }
    public string ApiKey { get => _apiKey; set => this.RaiseAndSetIfChanged(ref _apiKey, value); }
    public string SelectedModel { get => _selectedModel; set => this.RaiseAndSetIfChanged(ref _selectedModel, value); }
    public string StatusText { get => _statusText; set => this.RaiseAndSetIfChanged(ref _statusText, value); }
    public bool IsBusy { get => _isBusy; set => this.RaiseAndSetIfChanged(ref _isBusy, value); }

    public string LogFormat
    {
        get => _logFormat;
        private set
        {
            this.RaiseAndSetIfChanged(ref _logFormat, value);
            this.RaisePropertyChanged(nameof(IsTextFormat));
            this.RaisePropertyChanged(nameof(IsJsonlFormat));
            this.RaisePropertyChanged(nameof(TextFormatBackground));
            this.RaisePropertyChanged(nameof(JsonlFormatBackground));
        }
    }

    public bool IsTextFormat => LogFormat == "text";
    public bool IsJsonlFormat => LogFormat == "jsonl";
    public string TextFormatBackground => IsTextFormat ? "#27272a" : "Transparent";
    public string JsonlFormatBackground => IsJsonlFormat ? "#27272a" : "Transparent";

    public string LogFormatMessage
    {
        get => _logFormatMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _logFormatMessage, value);
            this.RaisePropertyChanged(nameof(HasLogFormatMessage));
            this.RaisePropertyChanged(nameof(LogFormatMessageForeground));
        }
    }

    public bool HasLogFormatMessage => !string.IsNullOrEmpty(LogFormatMessage);

    public bool LogFormatMessageIsError
    {
        get => _logFormatMessageIsError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _logFormatMessageIsError, value);
            this.RaisePropertyChanged(nameof(LogFormatMessageForeground));
        }
    }

    public string LogFormatMessageForeground => LogFormatMessageIsError ? "#ef4444" : "#4ade80";

    public bool IsLogFormatBusy
    {
        get => _isLogFormatBusy;
        private set => this.RaiseAndSetIfChanged(ref _isLogFormatBusy, value);
    }

    /// <summary>
    /// Hide to the tray on close instead of exiting. Persisted on every change:
    /// there is one setting and one writer, so a Save step would only add a way to
    /// leave the page out of sync with disk.
    /// </summary>
    public bool CloseToTray
    {
        get => _closeToTray;
        private set
        {
            // Do not branch on RaiseAndSetIfChanged's return here: in this
            // ReactiveUI flavour it is the new value, not "changed", so
            // `if (!...) return;` silently skipped every write of false.
            if (_closeToTray == value)
            {
                return;
            }

            this.RaiseAndSetIfChanged(ref _closeToTray, value);
            _settings.SetCloseToTray(value);
        }
    }

    public void SetCloseToTray(bool enabled) => CloseToTray = enabled;

    public ObservableCollection<string> Models { get; } = [];

    public InstancesViewModel Instances { get; }

    /// <summary>The row the rename box and the test button act on.</summary>
    public InstanceRowViewModel? SelectedInstance
    {
        get => _selectedInstance;
        set => this.RaiseAndSetIfChanged(ref _selectedInstance, value);
    }

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> FetchModelsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> TestCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetLogFormatCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ToggleAddFormCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddInstanceCommand { get; }
    public ReactiveCommand<InstanceRowViewModel?, System.Reactive.Unit> RemoveInstanceCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RenameInstanceCommand { get; }
    public ReactiveCommand<InstanceRowViewModel?, System.Reactive.Unit> TestInstanceCommand { get; }

    public SettingsViewModel(
        Func<ElingApiClient?> activeApi,
        InstancesViewModel instances,
        DesktopSettingsStore settings,
        ILogger<SettingsViewModel> logger)
    {
        _activeApi = activeApi;
        Instances = instances;
        _settings = settings;
        _logger = logger;

        LoadCommand = ReactiveCommand.CreateFromTask(() => LoadAsync());
        FetchModelsCommand = ReactiveCommand.CreateFromTask(() => FetchModelsAsync());
        TestCommand = ReactiveCommand.CreateFromTask(() => TestAsync());
        SaveCommand = ReactiveCommand.CreateFromTask(() => SaveAsync());
        SetLogFormatCommand = ReactiveCommand.CreateFromTask<string>(SetLogFormatAsync);
        ToggleAddFormCommand = ReactiveCommand.Create(() =>
        {
            Instances.IsAddFormOpen = !Instances.IsAddFormOpen;
        });
        AddInstanceCommand = ReactiveCommand.Create(AddInstance);
        RemoveInstanceCommand = ReactiveCommand.Create<InstanceRowViewModel?>(RemoveInstance);
        RenameInstanceCommand = ReactiveCommand.Create(RenameInstance);
        TestInstanceCommand = ReactiveCommand.CreateFromTask<InstanceRowViewModel?>(TestInstanceAsync);
    }

    public async Task LoadAsync()
    {
        try
        {
            // Backing field, not the property: loading must not write the value back.
            _closeToTray = _settings.GetCloseToTray();
            this.RaisePropertyChanged(nameof(CloseToTray));
            var api = _activeApi();
            if (api is null)
            {
                StatusText = "No active instance.";
                return;
            }

            var provider = await api.GetProviderAsync();
            if (provider != null)
            {
                ProviderBaseUrl = provider.BaseUrl ?? "";
                _selectedModel = provider.Model ?? "";
                this.RaisePropertyChanged(nameof(SelectedModel));
                Models.Clear();
                foreach (var model in provider.ModelsCached)
                {
                    Models.Add(model);
                }

                if (!string.IsNullOrEmpty(_selectedModel) && !Models.Contains(_selectedModel))
                {
                    Models.Insert(0, _selectedModel);
                }
            }

            var logConfig = await api.GetLogConfigAsync();
            if (logConfig?.Format is { Length: > 0 } format)
            {
                LogFormat = NormalizeFormat(format);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load settings");
            StatusText = $"Load failed: {ex.Message}";
        }
    }

    private void AddInstance()
    {
        var error = Instances.AddInstance(Instances.NewInstanceName, Instances.NewInstanceAddress);
        if (error is not null)
        {
            return;
        }

        Instances.NewInstanceName = "";
        Instances.NewInstanceAddress = "";
        Instances.IsAddFormOpen = false;
    }

    private void RemoveInstance(InstanceRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        // Removing a configured backend cannot be undone, so the first click asks.
        if (!ReferenceEquals(_removePending, row))
        {
            _removePending = row;
            StatusText = $"Click Remove again to confirm removing \"{row.Name}\".";
            return;
        }

        _removePending = null;
        var error = Instances.RemoveInstance(row);
        if (error is not null)
        {
            StatusText = error;
            return;
        }

        if (ReferenceEquals(SelectedInstance, row))
        {
            SelectedInstance = null;
        }
    }

    private void RenameInstance()
    {
        if (SelectedInstance is not { } row)
        {
            return;
        }

        Instances.RenameInstance(row, Instances.RenameText);
    }

    private async Task TestInstanceAsync(InstanceRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var verdict = await Instances.TestInstanceAsync(row);
            StatusText = $"{row.Name}: {verdict}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task FetchModelsAsync()
    {
        _logger.LogInformation("Settings fetch models");
        var api = _activeApi();
        if (api is null)
        {
            StatusText = "No active instance.";
            return;
        }

        IsBusy = true;
        try
        {
            var models = await api.FetchModelsAsync();
            Models.Clear();
            foreach (var model in models)
            {
                Models.Add(model);
            }

            if (!string.IsNullOrEmpty(SelectedModel) && !Models.Contains(SelectedModel))
            {
                Models.Insert(0, SelectedModel);
            }

            StatusText = models.Count == 0 ? "No models returned." : $"Found {models.Count} model(s).";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch models");
            StatusText = $"Fetch failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task TestAsync()
    {
        _logger.LogInformation("Settings test provider");
        var api = _activeApi();
        if (api is null)
        {
            StatusText = "No active instance.";
            return;
        }

        IsBusy = true;
        try
        {
            var result = await api.TestProviderAsync();
            StatusText = result?.Ok == true ? $"OK: {result.Message}" : $"Failed: {result?.Message ?? "No response from backend"}";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test provider");
            StatusText = $"Test failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static string NormalizeFormat(string? format) =>
        string.Equals(format, "jsonl", StringComparison.OrdinalIgnoreCase) ? "jsonl" : "text";

    /// <summary>
    /// Applies the format immediately - there is one setting and one writer, so
    /// a Save step would only add a way to leave the page out of sync with the
    /// server. The badge moves at once and rolls back on failure.
    /// </summary>
    private async Task SetLogFormatAsync(string? format)
    {
        var next = NormalizeFormat(format);
        if (next == LogFormat || IsLogFormatBusy) return;

        var api = _activeApi();
        if (api is null)
        {
            LogFormatMessageIsError = true;
            LogFormatMessage = "No active instance.";
            return;
        }

        var previous = LogFormat;
        LogFormat = next;
        IsLogFormatBusy = true;
        LogFormatMessage = "";
        try
        {
            var updated = await api.UpdateLogConfigAsync(next);
            if (updated is null)
            {
                LogFormat = previous;
                LogFormatMessageIsError = true;
                LogFormatMessage = "Failed to save the log format.";
                return;
            }

            LogFormat = NormalizeFormat(updated.Format);
            LogFormatMessageIsError = false;
            LogFormatMessage = $"Log format is now {LogFormat}. This host switched immediately; running MCP sessions keep their format until they end.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to switch the log format");
            LogFormat = previous;
            LogFormatMessageIsError = true;
            LogFormatMessage = $"Failed to save the log format: {ex.Message}";
        }
        finally
        {
            IsLogFormatBusy = false;
        }
    }

    private async Task SaveAsync()
    {
        _logger.LogInformation("Settings save providerSet={ProviderSet} keyProvided={KeyProvided}",
            !string.IsNullOrWhiteSpace(ProviderBaseUrl), !string.IsNullOrEmpty(ApiKey));
        var api = _activeApi();
        if (api is null)
        {
            StatusText = "No active instance.";
            return;
        }

        IsBusy = true;
        try
        {
            var saved = await api.UpdateProviderAsync(
                string.IsNullOrWhiteSpace(ProviderBaseUrl) ? null : ProviderBaseUrl.Trim(),
                string.IsNullOrWhiteSpace(SelectedModel) ? null : SelectedModel.Trim(),
                string.IsNullOrEmpty(ApiKey) ? null : ApiKey);
            StatusText = saved != null ? "Saved." : "Save failed: backend unreachable.";
            ApiKey = "";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save settings");
            StatusText = $"Save failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }
}
