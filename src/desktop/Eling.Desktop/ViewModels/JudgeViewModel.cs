using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Judge page: the semantic judge's provider settings, the model probe and
/// the connection test. The dashboard's Judge page is the reference. The
/// backend owns the configuration file; this page only edits it through the
/// API, so the API key is write-only and reported as "stored or not".
/// </summary>
public class JudgeViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<JudgeViewModel> _logger;

    private bool _loading;
    private bool _saving;
    private bool _testing;
    private bool _fetchingModels;
    private bool _enabled;
    private string _baseUrl = "";
    private string _model = "";
    private string _apiKey = "";
    private string _timeoutSeconds = "10";
    private bool _hasApiKey;
    private bool _isConfigured;
    private string _statusMessage = "";
    private bool _statusIsError;
    private string _testMessage = "";
    private bool _testOk;
    private bool _hasTestResult;

    public JudgeViewModel(ElingApiClient apiClient, ILogger<JudgeViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        SaveCommand = ReactiveCommand.CreateFromTask(SaveAsync);
        TestConnectionCommand = ReactiveCommand.CreateFromTask(TestConnectionAsync);
        FetchModelsCommand = ReactiveCommand.CreateFromTask(() => FetchModelsCoreAsync(showFeedback: true));
    }

    public ObservableCollection<string> AvailableModels { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> TestConnectionCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> FetchModelsCommand { get; }

    public bool Loading
    {
        get => _loading;
        private set
        {
            if (_loading == value) return;
            this.RaiseAndSetIfChanged(ref _loading, value);
            RaiseBadge();
        }
    }

    public bool Saving
    {
        get => _saving;
        private set => this.RaiseAndSetIfChanged(ref _saving, value);
    }

    public bool Testing
    {
        get => _testing;
        private set
        {
            if (_testing == value) return;
            this.RaiseAndSetIfChanged(ref _testing, value);
            this.RaisePropertyChanged(nameof(CanTest));
        }
    }

    public bool FetchingModels
    {
        get => _fetchingModels;
        private set
        {
            if (_fetchingModels == value) return;
            this.RaiseAndSetIfChanged(ref _fetchingModels, value);
            this.RaisePropertyChanged(nameof(CanFetchModels));
        }
    }

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            this.RaiseAndSetIfChanged(ref _enabled, value);
            RaiseBadge();
        }
    }

    public string BaseUrl
    {
        get => _baseUrl;
        set
        {
            if (_baseUrl == value) return;
            this.RaiseAndSetIfChanged(ref _baseUrl, value);
            this.RaisePropertyChanged(nameof(CanFetchModels));
            this.RaisePropertyChanged(nameof(CanTest));
        }
    }

    public string Model
    {
        get => _model;
        set => this.RaiseAndSetIfChanged(ref _model, value);
    }

    /// <summary>Write-only: sent on save, cleared afterwards, never read back.</summary>
    public string ApiKey
    {
        get => _apiKey;
        set => this.RaiseAndSetIfChanged(ref _apiKey, value);
    }

    public string TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => this.RaiseAndSetIfChanged(ref _timeoutSeconds, value);
    }

    public bool HasApiKey
    {
        get => _hasApiKey;
        private set => this.RaiseAndSetIfChanged(ref _hasApiKey, value);
    }

    public bool IsConfigured
    {
        get => _isConfigured;
        private set
        {
            if (_isConfigured == value) return;
            this.RaiseAndSetIfChanged(ref _isConfigured, value);
            RaiseBadge();
            this.RaisePropertyChanged(nameof(CanTest));
        }
    }

    public bool HasModels => AvailableModels.Count > 0;

    public bool CanFetchModels => !FetchingModels && !string.IsNullOrWhiteSpace(BaseUrl);

    public bool CanTest => !Testing && (!string.IsNullOrWhiteSpace(BaseUrl) || IsConfigured);

    public string BadgeText =>
        Loading ? "Loading..."
        : Enabled && IsConfigured ? "Active & Configured"
        : Enabled ? "Enabled (Incomplete)"
        : "Disabled (Heuristic Dedup)";

    public string BadgeForeground =>
        Loading ? "#9ca3af"
        : Enabled && IsConfigured ? "#4ade80"
        : Enabled ? "#f59e0b"
        : "#9ca3af";

    public string BadgeBackground =>
        Loading ? "#1f1f22"
        : Enabled && IsConfigured ? "#12291a"
        : Enabled ? "#2a2013"
        : "#1f1f22";

    public string StatusMessage
    {
        get => _statusMessage;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusMessage, value);
            this.RaisePropertyChanged(nameof(HasStatus));
        }
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

    public bool StatusIsError
    {
        get => _statusIsError;
        private set
        {
            this.RaiseAndSetIfChanged(ref _statusIsError, value);
            this.RaisePropertyChanged(nameof(StatusForeground));
        }
    }

    public string StatusForeground => StatusIsError ? "#ef4444" : "#4ade80";

    public string TestMessage
    {
        get => _testMessage;
        private set => this.RaiseAndSetIfChanged(ref _testMessage, value);
    }

    public bool TestOk
    {
        get => _testOk;
        private set
        {
            this.RaiseAndSetIfChanged(ref _testOk, value);
            this.RaisePropertyChanged(nameof(TestResultTitle));
            this.RaisePropertyChanged(nameof(TestResultForeground));
        }
    }

    public bool HasTestResult
    {
        get => _hasTestResult;
        private set => this.RaiseAndSetIfChanged(ref _hasTestResult, value);
    }

    public string TestResultTitle => TestOk ? "Connection Successful" : "Connection Failed";

    public string TestResultForeground => TestOk ? "#4ade80" : "#ef4444";

    /// <summary>Reads the stored configuration, then pre-fetches the model list like the dashboard does.</summary>
    public async Task LoadAsync()
    {
        Loading = true;
        try
        {
            var config = await _apiClient.GetJudgeConfigAsync();
            if (config is null)
            {
                SetStatus("Failed to load judge configuration.", true);
                return;
            }

            ApplyConfig(config);
            if (!string.IsNullOrWhiteSpace(BaseUrl))
            {
                await FetchModelsCoreAsync(showFeedback: false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the judge configuration");
            SetStatus($"Failed to load judge configuration: {ex.Message}", true);
        }
        finally
        {
            Loading = false;
        }
    }

    public async Task SaveAsync()
    {
        if (Saving) return;

        Saving = true;
        try
        {
            var timeout = int.TryParse(TimeoutSeconds, out var parsed) && parsed > 0 ? parsed : 10;
            var updated = await _apiClient.UpdateJudgeConfigAsync(
                Enabled,
                TrimmedOrNull(BaseUrl),
                TrimmedOrNull(Model),
                NullIfEmpty(ApiKey),
                timeout);
            if (updated is null)
            {
                SetStatus("Failed to save configuration.", true);
                return;
            }

            ApplyConfig(updated);
            ApiKey = "";
            SetStatus("Semantic judge configuration saved successfully.", false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save the judge configuration");
            SetStatus($"Failed to save configuration: {ex.Message}", true);
        }
        finally
        {
            Saving = false;
        }
    }

    public async Task TestConnectionAsync()
    {
        if (Testing) return;

        Testing = true;
        HasTestResult = false;
        SetStatus("", false);
        try
        {
            var result = await _apiClient.TestJudgeConnectionAsync(
                TrimmedOrNull(BaseUrl),
                TrimmedOrNull(Model),
                NullIfEmpty(ApiKey));
            ShowTestResult(result?.Ok ?? false, result?.Message ?? "Connection test failed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test the judge provider");
            ShowTestResult(false, $"Connection test failed: {ex.Message}");
        }
        finally
        {
            Testing = false;
        }
    }

    private async Task FetchModelsCoreAsync(bool showFeedback)
    {
        var baseUrl = BaseUrl.Trim();
        if (baseUrl.Length == 0) return;

        FetchingModels = true;
        if (showFeedback) SetStatus("", false);
        try
        {
            var models = await _apiClient.FetchJudgeModelsAsync(baseUrl, NullIfEmpty(ApiKey));
            if (models is null)
            {
                if (showFeedback) SetStatus("Failed to fetch models from the provider.", true);
                return;
            }

            ApplyModels(models);
            if (showFeedback) SetStatus($"Retrieved {models.Count} model(s) from provider.", false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch the judge provider models");
            if (showFeedback) SetStatus($"Failed to fetch models: {ex.Message}", true);
        }
        finally
        {
            FetchingModels = false;
        }
    }

    private void ApplyConfig(JudgeConfigDto config)
    {
        Enabled = config.Enabled;
        BaseUrl = config.BaseUrl ?? "";
        Model = config.Model ?? "";
        HasApiKey = config.HasApiKey;
        IsConfigured = config.IsConfigured;
        TimeoutSeconds = config.TimeoutSeconds is { } timeout ? timeout.ToString() : "10";
    }

    /// <summary>
    /// Keeps the response order, keeps the current selection when the provider
    /// still offers it, and falls back to the first model otherwise - the same
    /// choice the dashboard's Select makes. The selected model is always in the
    /// list so the ComboBox can show it.
    /// </summary>
    private void ApplyModels(IReadOnlyList<string> models)
    {
        var current = Model;
        var next = !string.IsNullOrEmpty(current) && models.Contains(current)
            ? current
            : models.Count > 0 ? models[0] : current;

        AvailableModels.Clear();
        foreach (var model in models)
        {
            AvailableModels.Add(model);
        }

        if (!string.IsNullOrEmpty(next) && !AvailableModels.Contains(next))
        {
            AvailableModels.Add(next);
        }

        Model = next;
        this.RaisePropertyChanged(nameof(HasModels));
    }

    private void ShowTestResult(bool ok, string message)
    {
        TestOk = ok;
        TestMessage = message;
        HasTestResult = true;
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }

    private void RaiseBadge()
    {
        this.RaisePropertyChanged(nameof(BadgeText));
        this.RaisePropertyChanged(nameof(BadgeForeground));
        this.RaisePropertyChanged(nameof(BadgeBackground));
    }

    private static string? TrimmedOrNull(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NullIfEmpty(string value) =>
        string.IsNullOrEmpty(value) ? null : value.Trim();
}
