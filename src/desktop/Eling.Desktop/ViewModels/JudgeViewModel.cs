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
/// The Judge page: which saved AI provider and model the semantic judge uses, the timeout, and a
/// test call. The providers are the AI Providers list; the judge keeps no endpoint or key of its own.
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
    private bool _applyingConfig;
    private ChatProviderDto? _selectedProvider;
    private string _model = "";
    private string _timeoutSeconds = "10";
    private bool _isConfigured;
    private string _problem = "";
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
        TestCommand = ReactiveCommand.CreateFromTask(TestAsync);
        FetchModelsCommand = ReactiveCommand.CreateFromTask(() => FetchModelsCoreAsync(showFeedback: true));
        OpenProvidersCommand = ReactiveCommand.Create(OpenProviders);
    }

    /// <summary>Raised by the link to AI Providers; the window shows that page.</summary>
    public event Action? OpenProvidersRequested;

    public ObservableCollection<ChatProviderDto> Providers { get; } = [];

    public ObservableCollection<string> AvailableModels { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> TestCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> FetchModelsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> OpenProvidersCommand { get; }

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

    /// <summary>The saved provider the judge calls. Choosing one loads its models.</summary>
    public ChatProviderDto? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (ReferenceEquals(_selectedProvider, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedProvider, value);
            this.RaisePropertyChanged(nameof(CanFetchModels));
            this.RaisePropertyChanged(nameof(CanTest));
            this.RaisePropertyChanged(nameof(ProviderKindText));
            if (_applyingConfig) return;

            // The model of the old provider does not belong to the new one.
            Model = "";
            AvailableModels.Clear();
            this.RaisePropertyChanged(nameof(HasModels));
            if (value is not null)
            {
                _ = FetchModelsCoreAsync(showFeedback: false);
            }
        }
    }

    public string ProviderKindText => SelectedProvider?.Kind == "claude-code" ? "Claude Code" : SelectedProvider is null ? "" : "API";

    public string Model
    {
        get => _model;
        set => this.RaiseAndSetIfChanged(ref _model, value);
    }

    public string TimeoutSeconds
    {
        get => _timeoutSeconds;
        set => this.RaiseAndSetIfChanged(ref _timeoutSeconds, value);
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

    /// <summary>Why the judge cannot run yet; empty when it can.</summary>
    public string Problem
    {
        get => _problem;
        private set
        {
            this.RaiseAndSetIfChanged(ref _problem, value);
            this.RaisePropertyChanged(nameof(HasProblem));
        }
    }

    public bool HasProblem => !IsConfigured && !string.IsNullOrEmpty(Problem);

    public bool HasModels => AvailableModels.Count > 0;

    public bool CanFetchModels => !FetchingModels && SelectedProvider is not null;

    public bool CanTest => !Testing && SelectedProvider is not null && !string.IsNullOrWhiteSpace(Model);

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

    public string TestResultTitle => TestOk ? "Judge Answered" : "Judge Test Failed";

    public string TestResultForeground => TestOk ? "#4ade80" : "#ef4444";

    /// <summary>Reads the stored configuration and the provider list, then loads the chosen provider's models.</summary>
    public async Task LoadAsync()
    {
        Loading = true;
        try
        {
            var providers = await _apiClient.GetChatProvidersAsync();
            if (providers.IsSuccess && providers.Value is { } list)
            {
                ReplaceProviders(list);
            }
            else
            {
                SetStatus(providers.Error.Length > 0 ? providers.Error : "Failed to load the AI providers.", true);
            }

            var config = await _apiClient.GetJudgeConfigAsync();
            if (config is null)
            {
                SetStatus("Failed to load judge configuration.", true);
                return;
            }

            ApplyConfig(config);
            if (SelectedProvider is not null)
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
                SelectedProvider?.Id ?? "",
                TrimmedOrNull(Model) ?? "",
                timeout);
            if (updated is null)
            {
                SetStatus("Failed to save configuration.", true);
                return;
            }

            ApplyConfig(updated);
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

    /// <summary>Runs one real judge call on the chosen provider and model. Nothing is saved.</summary>
    public async Task TestAsync()
    {
        if (Testing) return;

        Testing = true;
        HasTestResult = false;
        SetStatus("", false);
        try
        {
            var result = await _apiClient.TestJudgeAsync(SelectedProvider?.Id, TrimmedOrNull(Model));
            ShowTestResult(result?.Ok ?? false, result?.Message ?? "The judge test failed.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to test the judge");
            ShowTestResult(false, $"The judge test failed: {ex.Message}");
        }
        finally
        {
            Testing = false;
        }
    }

    public void OpenProviders() => OpenProvidersRequested?.Invoke();

    private async Task FetchModelsCoreAsync(bool showFeedback)
    {
        var provider = SelectedProvider;
        if (provider is null) return;

        FetchingModels = true;
        if (showFeedback) SetStatus("", false);
        try
        {
            var result = await _apiClient.FetchChatProviderModelsAsync(provider.Id);
            if (result.Value is not { } list)
            {
                if (showFeedback) SetStatus(result.Error.Length > 0 ? result.Error : "Failed to fetch models from the AI provider.", true);
                return;
            }

            ApplyModels(list.Models);
            if (showFeedback) SetStatus($"Retrieved {list.Models.Count} model(s) from the AI provider.", false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch the models of the judge's provider");
            if (showFeedback) SetStatus($"Failed to fetch models: {ex.Message}", true);
        }
        finally
        {
            FetchingModels = false;
        }
    }

    private void ReplaceProviders(IReadOnlyList<ChatProviderDto> list)
    {
        Providers.Clear();
        foreach (var provider in list)
        {
            Providers.Add(provider);
        }
    }

    private void ApplyConfig(JudgeConfigDto config)
    {
        _applyingConfig = true;
        try
        {
            Enabled = config.Enabled;
            SelectedProvider = config.ProviderId is null ? null : Providers.FirstOrDefault(p => p.Id == config.ProviderId);
            Model = config.Model ?? "";
            TimeoutSeconds = config.TimeoutSeconds.ToString();
            IsConfigured = config.IsConfigured;
            Problem = config.Problem ?? "";
        }
        finally
        {
            _applyingConfig = false;
        }
    }

    /// <summary>
    /// Keeps the response order, keeps the current selection when the provider still offers it, and
    /// falls back to the first model otherwise, the same choice the dashboard makes.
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
        this.RaisePropertyChanged(nameof(CanTest));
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
}
