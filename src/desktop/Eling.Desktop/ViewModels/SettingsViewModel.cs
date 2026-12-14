using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

public class SettingsViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly DesktopSettingsStore _settings;
    private readonly ILogger<SettingsViewModel> _logger;

    private string _backendUrl = "";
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

    public string BackendUrl { get => _backendUrl; set => this.RaiseAndSetIfChanged(ref _backendUrl, value); }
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

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> LoadCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> FetchModelsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> TestCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetLogFormatCommand { get; }

    public SettingsViewModel(
        ElingApiClient apiClient,
        DesktopSettingsStore settings,
        ILogger<SettingsViewModel> logger)
    {
        _apiClient = apiClient;
        _settings = settings;
        _logger = logger;

        LoadCommand = ReactiveCommand.CreateFromTask(() => LoadAsync());
        FetchModelsCommand = ReactiveCommand.CreateFromTask(() => FetchModelsAsync());
        TestCommand = ReactiveCommand.CreateFromTask(() => TestAsync());
        SaveCommand = ReactiveCommand.CreateFromTask(() => SaveAsync());
        SetLogFormatCommand = ReactiveCommand.CreateFromTask<string>(SetLogFormatAsync);
    }

    public async Task LoadAsync()
    {
        try
        {
            BackendUrl = _settings.GetBackendUrl() ?? "";
            // Backing field, not the property: loading must not write the value back.
            _closeToTray = _settings.GetCloseToTray();
            this.RaisePropertyChanged(nameof(CloseToTray));
            var provider = await _apiClient.GetProviderAsync();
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

            var logConfig = await _apiClient.GetLogConfigAsync();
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

    private async Task FetchModelsAsync()
    {
        _logger.LogInformation("Settings fetch models");
        IsBusy = true;
        try
        {
            var models = await _apiClient.FetchModelsAsync();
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
        IsBusy = true;
        try
        {
            var result = await _apiClient.TestProviderAsync();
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

        var previous = LogFormat;
        LogFormat = next;
        IsLogFormatBusy = true;
        LogFormatMessage = "";
        try
        {
            var updated = await _apiClient.UpdateLogConfigAsync(next);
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
        _logger.LogInformation("Settings save backendUrlSet={BackendSet} providerSet={ProviderSet} keyProvided={KeyProvided}",
            !string.IsNullOrWhiteSpace(BackendUrl), !string.IsNullOrWhiteSpace(ProviderBaseUrl), !string.IsNullOrEmpty(ApiKey));
        IsBusy = true;
        try
        {
            _settings.SetBackendUrl(string.IsNullOrWhiteSpace(BackendUrl) ? null : BackendUrl.Trim());
            var saved = await _apiClient.UpdateProviderAsync(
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
