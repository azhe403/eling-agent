using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Core.Apiker;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Apiker page: the module tree on the left and the selected module's
/// settings on the right (General, Headers, Environments). The dashboard page
/// is the reference. Every settings form edits a draft and has a Cancel that
/// returns it to the stored values; a save reloads the detail.
/// </summary>
public class ApikerViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ApikerViewModel> _logger;
    private IReadOnlyList<ApikerEnvironmentDto> _environmentsSource = [];
    private ApikerTreeRow? _selectedModule;
    private ApikerModuleDto? _module;
    private string _selectedSection = "general";
    private string _generalName = "";
    private string _generalDescription = "";
    private ApikerParentOption? _generalParent;
    private bool _loading;
    private bool _busy;
    private string _statusMessage = "";
    private bool _statusIsError;
    private bool _isNewEndpointOpen;
    private string _newEndpointMethod = "GET";
    private string _newEndpointPath = "";
    private string _newEndpointName = "";
    private string _newEndpointFolder = "";
    private bool _scheduleEnabled;
    private string _scheduleInterval = "60";
    private bool _savedScheduleEnabled;
    private int _savedScheduleInterval = 60;
    private ApikerRequestRow? _selectedRequest;
    private string _requestMethodDraft = "GET";
    private string _requestPathDraft = "";
    private string _requestBodyDraft = "";
    private string _responseText = "";
    private bool _hasResponse;

    public ApikerViewModel(
        ElingApiClient apiClient,
        ILogger<ApikerViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        SetSectionCommand = ReactiveCommand.Create<string>(section => SelectedSection = section ?? "general");
        SaveGeneralCommand = ReactiveCommand.CreateFromTask(SaveGeneralAsync);
        CancelGeneralCommand = ReactiveCommand.Create(ResetGeneral);
        AddHeaderCommand = ReactiveCommand.Create(AddHeader);
        RemoveHeaderCommand = ReactiveCommand.Create<ApikerHeaderDraft>(RemoveHeader);
        SaveHeadersCommand = ReactiveCommand.CreateFromTask(SaveHeadersAsync);
        CancelHeadersCommand = ReactiveCommand.Create(ResetHeaders);
        AddEnvironmentCommand = ReactiveCommand.Create(AddEnvironment);
        RemoveEnvironmentCommand = ReactiveCommand.Create<ApikerEnvironmentDraft>(RemoveEnvironment);
        SaveEnvironmentsCommand = ReactiveCommand.CreateFromTask(SaveEnvironmentsAsync);
        CancelEnvironmentsCommand = ReactiveCommand.Create(ResetEnvironments);
        EditSourceUrlCommand = ReactiveCommand.Create<ApikerSourceRow>(EditSourceUrl);
        CancelSourceUrlCommand = ReactiveCommand.Create<ApikerSourceRow>(row => row.EditingUrl = false);
        SaveSourceUrlCommand = ReactiveCommand.CreateFromTask<ApikerSourceRow>(SaveSourceUrlAsync);
        EditSourceNameCommand = ReactiveCommand.Create<ApikerSourceRow>(EditSourceName);
        CancelSourceNameCommand = ReactiveCommand.Create<ApikerSourceRow>(row => row.EditingName = false);
        SaveSourceNameCommand = ReactiveCommand.CreateFromTask<ApikerSourceRow>(SaveSourceNameAsync);
        ResolveSourcesCommand = ReactiveCommand.CreateFromTask(ResolveSourcesAsync);
        SaveScheduleCommand = ReactiveCommand.CreateFromTask(SaveScheduleAsync);
        OpenNewEndpointCommand = ReactiveCommand.Create(OpenNewEndpoint);
        CreateEndpointCommand = ReactiveCommand.CreateFromTask(CreateEndpointAsync);
        CancelNewEndpointCommand = ReactiveCommand.Create(CancelNewEndpoint);
        SaveRequestPathCommand = ReactiveCommand.CreateFromTask(SaveRequestPathAsync);
        CancelRequestPathCommand = ReactiveCommand.Create(ResetRequestDrafts);
        SendRequestCommand = ReactiveCommand.CreateFromTask(SendRequestAsync);
    }

    public ObservableCollection<ApikerTreeRow> ModuleRows { get; } = [];

    /// <summary>The General form's parent choices: every module except this one and its subtree.</summary>
    public ObservableCollection<ApikerParentOption> ParentOptions { get; } = [];

    public ObservableCollection<ApikerHeaderDraft> HeaderDrafts { get; } = [];

    public ObservableCollection<ApikerEnvironmentDraft> EnvironmentDrafts { get; } = [];

    /// <summary>The OpenAPI source chain, highest priority first, with inline edit state.</summary>
    public ObservableCollection<ApikerSourceRow> SourceRows { get; } = [];

    /// <summary>The selected module's stored requests, spec-generated and manual.</summary>
    public ObservableCollection<ApikerRequestRow> RequestRows { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<string, System.Reactive.Unit> SetSectionCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveGeneralCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelGeneralCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddHeaderCommand { get; }
    public ReactiveCommand<ApikerHeaderDraft, System.Reactive.Unit> RemoveHeaderCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveHeadersCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelHeadersCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> AddEnvironmentCommand { get; }
    public ReactiveCommand<ApikerEnvironmentDraft, System.Reactive.Unit> RemoveEnvironmentCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveEnvironmentsCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelEnvironmentsCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> EditSourceUrlCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> CancelSourceUrlCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> SaveSourceUrlCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> EditSourceNameCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> CancelSourceNameCommand { get; }
    public ReactiveCommand<ApikerSourceRow, System.Reactive.Unit> SaveSourceNameCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ResolveSourcesCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveScheduleCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> OpenNewEndpointCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CreateEndpointCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelNewEndpointCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SaveRequestPathCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelRequestPathCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SendRequestCommand { get; }

    /// <summary>The module detail read in flight, so callers can await it.</summary>
    public Task? PendingDetailLoad { get; private set; }

    public ApikerTreeRow? SelectedModule
    {
        get => _selectedModule;
        set
        {
            if (ReferenceEquals(_selectedModule, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedModule, value);
            this.RaisePropertyChanged(nameof(HasSelection));
            this.RaisePropertyChanged(nameof(SelectedTitle));
            if (value is not null)
            {
                PendingDetailLoad = LoadDetailAsync(value.Id);
            }
        }
    }

    public string SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (_selectedSection == value) return;
            this.RaiseAndSetIfChanged(ref _selectedSection, value);
            this.RaisePropertyChanged(nameof(IsGeneralSection));
            this.RaisePropertyChanged(nameof(IsHeadersSection));
            this.RaisePropertyChanged(nameof(IsEnvironmentsSection));
            this.RaisePropertyChanged(nameof(IsSourceSection));
        }
    }

    public bool IsGeneralSection => SelectedSection == "general";
    public bool IsHeadersSection => SelectedSection == "headers";
    public bool IsEnvironmentsSection => SelectedSection == "environments";
    public bool IsSourceSection => SelectedSection == "source";

    public string GeneralName
    {
        get => _generalName;
        set => this.RaiseAndSetIfChanged(ref _generalName, value);
    }

    public string GeneralDescription
    {
        get => _generalDescription;
        set => this.RaiseAndSetIfChanged(ref _generalDescription, value);
    }

    public ApikerParentOption? GeneralParent
    {
        get => _generalParent;
        set => this.RaiseAndSetIfChanged(ref _generalParent, value);
    }

    /// <summary>Auto reimport for every URL source of the module, edited as one draft.</summary>
    public bool ScheduleEnabled
    {
        get => _scheduleEnabled;
        set
        {
            if (_scheduleEnabled == value) return;
            this.RaiseAndSetIfChanged(ref _scheduleEnabled, value);
            this.RaisePropertyChanged(nameof(ScheduleDirty));
        }
    }

    public string ScheduleInterval
    {
        get => _scheduleInterval;
        set
        {
            if (_scheduleInterval == value) return;
            this.RaiseAndSetIfChanged(ref _scheduleInterval, value);
            this.RaisePropertyChanged(nameof(ScheduleDirty));
        }
    }

    public bool HasUrlSources => SourceRows.Any(row => row.IsUrlSource);

    public bool HasSources => SourceRows.Count > 0;

    /// <summary>The methods a manual endpoint may choose.</summary>
    public IReadOnlyList<string> Methods => ApikerManualRequestRules.SupportedMethods;

    public bool IsNewEndpointOpen
    {
        get => _isNewEndpointOpen;
        private set => this.RaiseAndSetIfChanged(ref _isNewEndpointOpen, value);
    }

    public string NewEndpointMethod
    {
        get => _newEndpointMethod;
        set => this.RaiseAndSetIfChanged(ref _newEndpointMethod, value);
    }

    public string NewEndpointPath
    {
        get => _newEndpointPath;
        set => this.RaiseAndSetIfChanged(ref _newEndpointPath, value);
    }

    public string NewEndpointName
    {
        get => _newEndpointName;
        set => this.RaiseAndSetIfChanged(ref _newEndpointName, value);
    }

    /// <summary>Optional folder path; a new endpoint can sit in a folder that has no requests yet.</summary>
    public string NewEndpointFolder
    {
        get => _newEndpointFolder;
        set => this.RaiseAndSetIfChanged(ref _newEndpointFolder, value);
    }

    /// <summary>
    /// The warning the dashboard shows: a manual endpoint under a URL OpenAPI
    /// source can go out of sync when the spec is reimported. Never blocks.
    /// </summary>
    public string NewEndpointWarning => HasUrlSources
        ? "This module is linked to an OpenAPI URL source. A manual endpoint is not part of that document, so a reimport can leave it out of sync or remove it."
        : "";

    public bool HasNewEndpointWarning => NewEndpointWarning.Length > 0;

    /// <summary>The request whose panel is open; null closes the panel.</summary>
    public ApikerRequestRow? SelectedRequest
    {
        get => _selectedRequest;
        set
        {
            if (ReferenceEquals(_selectedRequest, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedRequest, value);
            this.RaisePropertyChanged(nameof(HasSelectedRequest));
            this.RaisePropertyChanged(nameof(SelectedRequestTitle));
            this.RaisePropertyChanged(nameof(ActiveBaseUrl));
            ResetRequestDrafts();
        }
    }

    public bool HasSelectedRequest => SelectedRequest is not null;

    public string SelectedRequestTitle => SelectedRequest is null
        ? ""
        : $"{SelectedRequest.DisplayName} ({SelectedRequest.Method})";

    /// <summary>The method being edited; Save writes it with the path.</summary>
    public string RequestMethodDraft
    {
        get => _requestMethodDraft;
        set
        {
            if (_requestMethodDraft == value) return;
            this.RaiseAndSetIfChanged(ref _requestMethodDraft, value);
            this.RaisePropertyChanged(nameof(RequestPathDirty));
        }
    }

    public string RequestPathDraft
    {
        get => _requestPathDraft;
        set
        {
            if (_requestPathDraft == value) return;
            this.RaiseAndSetIfChanged(ref _requestPathDraft, value);
            this.RaisePropertyChanged(nameof(RequestPathDirty));
        }
    }

    /// <summary>The body sent by this run; seeded from the stored step.</summary>
    public string RequestBodyDraft
    {
        get => _requestBodyDraft;
        set => this.RaiseAndSetIfChanged(ref _requestBodyDraft, value);
    }

    /// <summary>True while the method or path draft differs from the stored step.</summary>
    public bool RequestPathDirty => SelectedRequest is not null
        && (RequestPathDraft != SelectedRequest.PathOrUrl || RequestMethodDraft != SelectedRequest.Method);

    /// <summary>The base URL of the environment a run would use, read-only.</summary>
    public string ActiveBaseUrl => ActiveEnvironment?.BaseUrl ?? "";

    /// <summary>The query parameters of the stored path, with editable values.</summary>
    public ObservableCollection<ApikerQueryRow> QueryRows { get; } = [];

    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    public bool HasResponse
    {
        get => _hasResponse;
        private set => this.RaiseAndSetIfChanged(ref _hasResponse, value);
    }

    /// <summary>True while the draft differs from the schedule the server last returned.</summary>
    public bool ScheduleDirty =>
        ScheduleEnabled != _savedScheduleEnabled
        || (ScheduleEnabled
            && int.TryParse(ScheduleInterval, out var minutes)
            && minutes != _savedScheduleInterval);

    public bool Loading
    {
        get => _loading;
        private set
        {
            this.RaiseAndSetIfChanged(ref _loading, value);
            this.RaisePropertyChanged(nameof(IsIdle));
        }
    }

    public bool Busy
    {
        get => _busy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _busy, value);
            this.RaisePropertyChanged(nameof(IsIdle));
        }
    }

    public bool IsIdle => !Loading && !Busy;

    public bool HasSelection => SelectedModule is not null;

    public bool HasModule => _module is not null;

    /// <summary>The environment a run would use: the default one, else the first.</summary>
    public ApikerEnvironmentDraft? ActiveEnvironment =>
        EnvironmentDrafts.FirstOrDefault(draft => draft.IsDefault) ?? EnvironmentDrafts.FirstOrDefault();

    /// <summary>True while the active environment refuses methods other than GET, HEAD and OPTIONS.</summary>
    public bool IsMutationGuarded => ActiveEnvironment?.BlocksMutations == true;

    public string MutationGuardNotice => IsMutationGuarded && ActiveEnvironment is { } active
        ? $"🛡 Mutation guard is on for {active.Name}: only GET, HEAD and OPTIONS requests can be sent."
        : "";

    public string SelectedTitle => SelectedModule?.Label ?? "Select a module";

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

    public async Task LoadAsync()
    {
        Loading = true;
        try
        {
            var tree = await _apiClient.GetApikerTreeAsync();
            if (tree is null)
            {
                SetStatus("Failed to load the Apiker tree.", true);
                return;
            }

            var selectedId = SelectedModule?.Id;
            ModuleRows.Clear();
            foreach (var row in ApikerTreeRow.Flatten(tree))
            {
                ModuleRows.Add(row);
            }

            SelectedModule = selectedId is null ? null : FindById(selectedId);
            if (SelectedModule is not null)
            {
                await LoadDetailAsync(SelectedModule.Id);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the Apiker tree");
            SetStatus($"Failed to load the Apiker tree: {ex.Message}", true);
        }
        finally
        {
            Loading = false;
        }
    }

    private ApikerTreeRow? FindById(string id)
    {
        foreach (var row in ModuleRows)
        {
            if (row.Id == id) return row;
        }

        return null;
    }

    /// <summary>
    /// Reads one module's detail (module, environments, source chain) and
    /// rebuilds every form's draft from it. A slower answer for a module that
    /// is no longer selected is dropped.
    /// </summary>
    private async Task LoadDetailAsync(string moduleId)
    {
        try
        {
            var detail = await _apiClient.GetApikerModuleAsync(moduleId);
            if (!string.Equals(SelectedModule?.Id, moduleId, StringComparison.Ordinal)) return;
            if (detail is null)
            {
                SetStatus("Failed to load the module.", true);
                return;
            }

            _module = detail.Module;
            _environmentsSource = detail.Environments;
            this.RaisePropertyChanged(nameof(HasModule));
            RebuildParentOptions();
            ResetGeneral();
            ResetHeaders();
            ResetEnvironments();
            ApplySources(detail.SpecSources);
            RebuildRequestRows(detail.Requests);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load Apiker module {Module}", moduleId);
        }
    }

    /// <summary>
    /// Every module except the selected one and its descendants, so the tree's
    /// parent rule is not offered a move the backend would refuse.
    /// </summary>
    private void RebuildParentOptions()
    {
        ParentOptions.Clear();
        ParentOptions.Add(new ApikerParentOption(null, "(root)"));
        if (SelectedModule is null) return;

        var skipping = false;
        var skipDepth = 0;
        foreach (var row in ModuleRows)
        {
            if (skipping)
            {
                if (row.Depth > skipDepth) continue;
                skipping = false;
            }

            if (row.Id == SelectedModule.Id)
            {
                skipping = true;
                skipDepth = row.Depth;
                continue;
            }

            ParentOptions.Add(new ApikerParentOption(row.Id, new string(' ', row.Depth * 2) + row.Name));
        }
    }

    /// <summary>The General form's Cancel: the stored module returns, edits are dropped.</summary>
    private void ResetGeneral()
    {
        GeneralName = _module?.Name ?? "";
        GeneralDescription = _module?.Description ?? "";
        GeneralParent = ParentOptions.FirstOrDefault(option => option.Id == _module?.ParentId)
            ?? ParentOptions.FirstOrDefault();
    }

    /// <summary>The Headers form's Cancel: the stored header list returns.</summary>
    private void ResetHeaders()
    {
        HeaderDrafts.Clear();
        foreach (var header in _module?.Headers ?? [])
        {
            HeaderDrafts.Add(new ApikerHeaderDraft(header));
        }
    }

    /// <summary>The Environments form's Cancel: every row is rebuilt from the last server answer.</summary>
    private void ResetEnvironments()
    {
        EnvironmentDrafts.Clear();
        if (_module is null) return;
        foreach (var environment in _environmentsSource)
        {
            var draft = new ApikerEnvironmentDraft(environment, _module.Id);
            WatchEnvironmentDraft(draft);
            EnvironmentDrafts.Add(draft);
        }

        RefreshMutationGuard();
    }

    /// <summary>The guard indicator follows the checkbox and the default flag as they change.</summary>
    private void WatchEnvironmentDraft(ApikerEnvironmentDraft draft) =>
        draft.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(ApikerEnvironmentDraft.IsDefault)
                or nameof(ApikerEnvironmentDraft.BlocksMutations)
                or nameof(ApikerEnvironmentDraft.Name))
            {
                RefreshMutationGuard();
            }
        };

    private void RefreshMutationGuard()
    {
        this.RaisePropertyChanged(nameof(ActiveEnvironment));
        this.RaisePropertyChanged(nameof(ActiveBaseUrl));
        this.RaisePropertyChanged(nameof(IsMutationGuarded));
        this.RaisePropertyChanged(nameof(MutationGuardNotice));
    }

    private void AddHeader() => HeaderDrafts.Add(new ApikerHeaderDraft());

    private void RemoveHeader(ApikerHeaderDraft? draft)
    {
        if (draft is not null) HeaderDrafts.Remove(draft);
    }

    private void AddEnvironment()
    {
        if (_module is null) return;
        var draft = new ApikerEnvironmentDraft(null, _module.Id);
        WatchEnvironmentDraft(draft);
        EnvironmentDrafts.Add(draft);
        RefreshMutationGuard();
    }

    private void RemoveEnvironment(ApikerEnvironmentDraft? draft)
    {
        if (draft is null) return;
        EnvironmentDrafts.Remove(draft);
        RefreshMutationGuard();
    }

    private async Task SaveGeneralAsync()
    {
        if (_module is not { } module) return;
        if (string.IsNullOrWhiteSpace(GeneralName))
        {
            SetStatus("Name is required.", true);
            return;
        }

        Busy = true;
        try
        {
            var updated = await _apiClient.UpdateApikerModuleAsync(
                module.Id,
                GeneralName.Trim(),
                GeneralParent?.Id,
                string.IsNullOrWhiteSpace(GeneralDescription) ? null : GeneralDescription.Trim());
            if (updated is null)
            {
                SetStatus("Failed to save the module (the parent may be invalid).", true);
                return;
            }

            SetStatus($"Saved {updated.Name}.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadAsync();
    }

    private async Task SaveHeadersAsync()
    {
        if (_module is not { } module) return;
        Busy = true;
        try
        {
            var headers = HeaderDrafts
                .Select(draft => draft.ToDto())
                .Where(header => header.Name.Length > 0)
                .ToList();
            var updated = await _apiClient.UpdateApikerModuleAsync(
                module.Id, module.Name, module.ParentId, module.Description, headers);
            if (updated is null)
            {
                SetStatus("Failed to save the headers.", true);
                return;
            }

            SetStatus("Headers saved.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(module.Id);
    }

    private async Task SaveEnvironmentsAsync()
    {
        if (_module is not { } module) return;
        Busy = true;
        try
        {
            var environments = EnvironmentDrafts.Select(draft => draft.ToDto()).ToList();
            // Only one environment can be the default; the first marked wins.
            var defaultIndex = environments.FindIndex(environment => environment.IsDefault);
            for (var i = 0; i < environments.Count; i++)
            {
                if (i != defaultIndex)
                {
                    environments[i] = environments[i] with { IsDefault = false };
                }
            }

            var saved = await _apiClient.SaveApikerEnvironmentsAsync(module.Id, environments);
            if (saved is null)
            {
                SetStatus("Failed to save the environments (each needs a name and an http(s) base URL).", true);
                return;
            }

            SetStatus("Environments saved.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(module.Id);
    }

    /// <summary>
    /// Replaces one source's document from a local file; the source keeps its
    /// id, priority and name. The view picks the file, the page saves it.
    /// </summary>
    public async Task ReimportSourceFileAsync(ApikerSourceRow? row, string filePath)
    {
        if (row is null || string.IsNullOrWhiteSpace(filePath)) return;
        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus($"Could not read {Path.GetFileName(filePath)}: {ex.Message}", true);
            return;
        }

        Busy = true;
        try
        {
            var updated = await _apiClient.ReimportApikerSourceFileAsync(row.Id, Path.GetFileName(filePath), content);
            if (updated is null)
            {
                SetStatus("Failed to reimport the file.", true);
                return;
            }

            SetStatus($"Reimported {row.EffectiveName}.", false);
        }
        finally
        {
            Busy = false;
        }

        if (_module is { } module)
        {
            await LoadDetailAsync(module.Id);
        }
    }

    /// <summary>Removes one source (and its payload file) from the module's chain.</summary>
    public async Task DeleteSourceAsync(ApikerSourceRow? row)
    {
        if (row is null) return;
        Busy = true;
        try
        {
            if (!await _apiClient.DeleteApikerSourceAsync(row.Id))
            {
                SetStatus("Failed to delete the source.", true);
                return;
            }

            SetStatus($"Deleted {row.EffectiveName}.", false);
        }
        finally
        {
            Busy = false;
        }

        if (_module is { } module)
        {
            await LoadDetailAsync(module.Id);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }

    private void RebuildRequestRows(IReadOnlyList<ApikerRequestDto> requests)
    {
        // Clearing the list drops the list's selection; the same request is
        // selected again by id afterwards, so the panel survives a reload.
        var selectedId = _selectedRequest?.Id;
        RequestRows.Clear();
        var hasSpecSource = HasSources;
        var hasUrlSource = HasUrlSources;
        foreach (var request in requests)
        {
            RequestRows.Add(new ApikerRequestRow(request, hasSpecSource, hasUrlSource));
        }

        if (selectedId is not null)
        {
            SelectedRequest = RequestRows.FirstOrDefault(row => row.Id == selectedId);
        }
    }

    /// <summary>The panel's drafts return to the stored step; Cancel and a reload use it.</summary>
    private void ResetRequestDrafts()
    {
        var step = SelectedRequest is { Request.Steps.Count: > 0 } request ? request.Request.Steps[0] : null;
        RequestMethodDraft = step?.Method.ToUpperInvariant() ?? "GET";
        RequestPathDraft = step?.PathOrUrl ?? "";
        RequestBodyDraft = step?.Body ?? "";
        QueryRows.Clear();
        foreach (var row in ApikerQueryRow.Parse(step?.PathOrUrl)) QueryRows.Add(row);
        ResponseText = "";
        HasResponse = false;
    }

    private async Task SaveRequestPathAsync()
    {
        if (SelectedRequest is not { } request) return;
        if (string.IsNullOrWhiteSpace(RequestPathDraft))
        {
            SetStatus("The path is required.", true);
            return;
        }

        Busy = true;
        try
        {
            var updated = await _apiClient.UpdateApikerRequestPathAsync(
                request.Id, RequestPathDraft.Trim(), RequestMethodDraft);
            if (updated is null)
            {
                SetStatus("Failed to save the path. A URL-sourced spec request is locked to its document.", true);
                return;
            }

            SetStatus($"Saved {updated.Name}.", false);
        }
        finally
        {
            Busy = false;
        }

        if (_module is not null) await LoadDetailAsync(_module.Id);
    }

    private async Task SendRequestAsync()
    {
        if (SelectedRequest is not { } request) return;
        // One value per name: the last row wins, like the URL the user sees.
        var query = QueryRows
            .Where(row => row.IsEnabled && row.Name.Length > 0)
            .GroupBy(row => row.Name)
            .ToDictionary(group => group.Key, group => group.Last().Value);
        var environment = ActiveEnvironment?.Name;

        Busy = true;
        try
        {
            var result = await _apiClient.RunApikerRequestAsync(
                request.Id,
                RequestBodyDraft,
                query,
                variables: null,
                string.IsNullOrWhiteSpace(environment) ? null : environment);
            if (result is null)
            {
                SetStatus("Failed to send the request.", true);
                return;
            }

            ResponseText = FormatResponse(result);
            HasResponse = true;
            SetStatus(
                result.Error is null ? $"Sent: HTTP {result.StatusCode} {result.ReasonPhrase}." : result.Error,
                result.Error is not null || !result.Ok);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>The run result as text: the status line, the headers, then the body.</summary>
    private static string FormatResponse(ApikerRunResult result)
    {
        var lines = new List<string>
        {
            $"HTTP {result.StatusCode} {result.ReasonPhrase} · {result.DurationMs} ms",
        };
        if (result.Error is not null) lines.Add($"Error: {result.Error}");
        if (result.TimedOut) lines.Add("The request timed out.");
        foreach (var header in result.Headers) lines.Add($"{header.Key}: {header.Value}");
        lines.Add("");
        if (result.IsBinary)
        {
            lines.Add("Binary response - the binary viewer comes in a later stage.");
        }
        else
        {
            lines.Add(result.Body ?? "");
        }

        if (result.BodyTruncated) lines.Add("(the body was truncated at the response cap)");
        return string.Join(Environment.NewLine, lines);
    }

    private void OpenNewEndpoint()
    {
        NewEndpointMethod = "GET";
        NewEndpointPath = "";
        NewEndpointName = "";
        NewEndpointFolder = "";
        IsNewEndpointOpen = true;
    }

    private void CancelNewEndpoint() => IsNewEndpointOpen = false;

    private async Task CreateEndpointAsync()
    {
        if (_module is not { } module) return;
        if (!ApikerManualRequestRules.IsSupportedMethod(NewEndpointMethod))
        {
            SetStatus("Choose a supported method.", true);
            return;
        }

        var pathError = ApikerManualRequestRules.ValidatePath(NewEndpointPath);
        if (pathError is not null)
        {
            SetStatus(pathError, true);
            return;
        }

        Busy = true;
        try
        {
            var created = await _apiClient.CreateApikerManualRequestAsync(
                module.Id,
                NewEndpointMethod,
                NewEndpointPath.Trim(),
                string.IsNullOrWhiteSpace(NewEndpointName) ? null : NewEndpointName.Trim(),
                string.IsNullOrWhiteSpace(NewEndpointFolder) ? null : NewEndpointFolder.Trim());
            if (created is null)
            {
                SetStatus("Failed to create the endpoint.", true);
                return;
            }

            SetStatus($"Created {created.Name}.", false);
            IsNewEndpointOpen = false;
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(module.Id);
    }

    /// <summary>
    /// Rebuilds the source rows and the one shared schedule draft. Old data may
    /// carry a different schedule per source; this reads the one it means: on
    /// when any URL source is on, with the first enabled interval, else the
    /// first stored one, else the minimum.
    /// </summary>
    private void ApplySources(IReadOnlyList<ApikerSpecSourceDto> sources)
    {
        SourceRows.Clear();
        foreach (var source in sources)
        {
            SourceRows.Add(new ApikerSourceRow(source));
        }

        var urlSources = sources
            .Where(source => string.Equals(source.Kind, "url", StringComparison.Ordinal))
            .ToList();
        var enabled = urlSources.Where(source => source.ScheduleEnabled).ToList();
        var interval = enabled.FirstOrDefault(source => source.IntervalMinutes is not null)?.IntervalMinutes
            ?? urlSources.FirstOrDefault(source => source.IntervalMinutes is not null)?.IntervalMinutes
            ?? 60;

        _savedScheduleEnabled = enabled.Count > 0;
        _savedScheduleInterval = Math.Max(60, interval);
        ScheduleEnabled = _savedScheduleEnabled;
        ScheduleInterval = _savedScheduleInterval.ToString();
        this.RaisePropertyChanged(nameof(ScheduleDirty));
        this.RaisePropertyChanged(nameof(HasUrlSources));
        this.RaisePropertyChanged(nameof(HasSources));
        this.RaisePropertyChanged(nameof(NewEndpointWarning));
        this.RaisePropertyChanged(nameof(HasNewEndpointWarning));
    }

    private void EditSourceUrl(ApikerSourceRow? row)
    {
        if (row is null) return;
        row.UrlDraft = row.UrlText;
        row.EditingUrl = true;
    }

    private void EditSourceName(ApikerSourceRow? row)
    {
        if (row is null) return;
        row.NameDraft = row.Source.NameOverride ?? "";
        row.EditingName = true;
    }

    private async Task SaveSourceUrlAsync(ApikerSourceRow? row)
    {
        if (row is null) return;
        var url = row.UrlDraft.Trim();
        if (!IsHttpUrl(url))
        {
            SetStatus("The URL must be an absolute http(s) URL.", true);
            return;
        }

        Busy = true;
        try
        {
            var updated = await _apiClient.UpdateApikerSourceUrlAsync(row.Id, url);
            if (updated is null)
            {
                SetStatus("Failed to save the source URL.", true);
                return;
            }

            row.Apply(updated);
            row.EditingUrl = false;
            SetStatus("URL saved. Resolve the chain to apply it.", false);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task SaveSourceNameAsync(ApikerSourceRow? row)
    {
        if (row is null) return;
        var name = row.NameDraft.Trim();
        Busy = true;
        try
        {
            // A blank draft clears the override, so the generated name returns.
            var updated = await _apiClient.UpdateApikerSourceNameAsync(row.Id, name.Length == 0 ? null : name);
            if (updated is null)
            {
                SetStatus("Failed to save the source name.", true);
                return;
            }

            row.Apply(updated);
            row.EditingName = false;
            SetStatus(name.Length == 0 ? "Name override cleared." : "Source name saved.", false);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ResolveSourcesAsync()
    {
        if (_module is not { } module) return;
        Busy = true;
        try
        {
            var resolved = await _apiClient.ResolveApikerSourcesAsync(module.Id);
            SetStatus(resolved ? "Source chain resolved." : "Failed to resolve the source chain.", !resolved);
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(module.Id);
    }

    private async Task SaveScheduleAsync()
    {
        if (_module is not { } module) return;
        if (!int.TryParse(ScheduleInterval, out var minutes) || minutes < 60)
        {
            SetStatus("The minimum schedule interval is 60 minutes.", true);
            return;
        }

        Busy = true;
        try
        {
            // One schedule for every URL source of the module.
            var saved = await _apiClient.SetApikerScheduleAsync(module.Id, ScheduleEnabled, minutes);
            if (saved is null)
            {
                SetStatus("Failed to save the schedule.", true);
                return;
            }

            SetStatus("Schedule saved.", false);
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(module.Id);
    }

    private static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}
