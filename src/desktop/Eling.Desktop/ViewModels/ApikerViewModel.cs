using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Eling.Core.Apiker;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Apiker page: the tree on the left, and on the right the opened request or
/// the settings of the selected module. The dashboard page is the reference. Every settings form edits a draft and has a Cancel that
/// returns it to the stored values; a save reloads the detail.
/// </summary>
public partial class ApikerViewModel : ViewModelBase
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
    private ApikerTreeRow? _selectedTreeRow;
    private IReadOnlyList<ApikerModuleNodeDto> _moduleTree = [];
    private bool _suppressTreeSelection;
    public ApikerViewModel(
        ElingApiClient apiClient,
        ILogger<ApikerViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        ToggleModuleCommand = ReactiveCommand.Create<ApikerTreeRow>(ToggleModule);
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
        CancelRequestPathCommand = ReactiveCommand.Create(ResetPathDrafts);
        SendRequestCommand = ReactiveCommand.CreateFromTask(SendRequestAsync);
        SavePresetCommand = ReactiveCommand.CreateFromTask(SavePresetAsync);
        TakeServerPresetCommand = ReactiveCommand.CreateFromTask(TakeServerPresetAsync);
        KeepMinePresetCommand = ReactiveCommand.CreateFromTask(KeepMinePresetAsync);
        OpenRenamePresetCommand = ReactiveCommand.Create<ApikerPresetRow>(preset => OpenPresetNameDialog(preset, duplicates: false));
        OpenDuplicatePresetCommand = ReactiveCommand.Create<ApikerPresetRow>(preset => OpenPresetNameDialog(preset, duplicates: true));
        OpenDeletePresetCommand = ReactiveCommand.Create<ApikerPresetRow>(OpenDeletePresetDialog);
        ConfirmPresetNameCommand = ReactiveCommand.CreateFromTask(ConfirmPresetNameAsync);
        CancelPresetNameCommand = ReactiveCommand.Create(() => { ShowPresetNameDialog = false; });
        ConfirmDeletePresetCommand = ReactiveCommand.CreateFromTask(ConfirmDeletePresetAsync);
        CancelDeletePresetCommand = ReactiveCommand.Create(() => { ShowDeletePresetDialog = false; });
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
    public ReactiveCommand<ApikerTreeRow, System.Reactive.Unit> ToggleModuleCommand { get; }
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
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> SavePresetCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> TakeServerPresetCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> KeepMinePresetCommand { get; }
    public ReactiveCommand<ApikerPresetRow, System.Reactive.Unit> OpenRenamePresetCommand { get; }
    public ReactiveCommand<ApikerPresetRow, System.Reactive.Unit> OpenDuplicatePresetCommand { get; }
    public ReactiveCommand<ApikerPresetRow, System.Reactive.Unit> OpenDeletePresetCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmPresetNameCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelPresetNameCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> ConfirmDeletePresetCommand { get; }
    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> CancelDeletePresetCommand { get; }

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
            this.RaisePropertyChanged(nameof(ShowsNothing));
            PendingDetailLoad = Task.CompletedTask;
            if (value is null) ClearModule();
            else if (_moduleDetails.TryGetValue(value.Id, out var detail)) ApplyDetail(detail);
            else PendingDetailLoad = LoadDetailAsync(value.Id);
        }
    }

    /// <summary>
    /// The tree's selected row: a module loads its detail, a request opens its
    /// editor while the module stays selected. The list binds this, not
    /// <see cref="SelectedModule"/>.
    /// </summary>
    public ApikerTreeRow? SelectedTreeRow
    {
        get => _selectedTreeRow;
        set
        {
            if (ReferenceEquals(_selectedTreeRow, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedTreeRow, value);
            if (_suppressTreeSelection || value is null) return;
            // A module is only selected; the view opens or closes it on a click.
            _highlightedModuleId = value.IsModule ? value.Id : null;
            if (value.IsRequest) OpenRequest(value);
        }
    }

    public string SelectedSection
    {
        get => _selectedSection;
        set
        {
            if (_selectedSection == value) return;
            this.RaiseAndSetIfChanged(ref _selectedSection, value);
            if (ActiveTab is { IsModule: true } tab && tab.Id == _module?.Id) tab.Section = value;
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
        set
        {
            this.RaiseAndSetIfChanged(ref _generalName, value);
            this.RaisePropertyChanged(nameof(IsGeneralDirty));
        }
    }

    public string GeneralDescription
    {
        get => _generalDescription;
        set
        {
            this.RaiseAndSetIfChanged(ref _generalDescription, value);
            this.RaisePropertyChanged(nameof(IsGeneralDirty));
        }
    }

    public ApikerParentOption? GeneralParent
    {
        get => _generalParent;
        set
        {
            this.RaiseAndSetIfChanged(ref _generalParent, value);
            this.RaisePropertyChanged(nameof(IsGeneralDirty));
        }
    }

    public bool IsGeneralDirty => _module is { } module
        && (GeneralName != module.Name || GeneralDescription != (module.Description ?? "") || GeneralParent?.Id != module.ParentId);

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

    /// <summary>A module that groups other modules takes no spec of its own, unless it already has one.</summary>
    public bool HasSourceSection => HasSources || SelectedModule?.Node is not { Children.Count: > 0 };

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
    public string NewEndpointWarning => NewEndpointModuleId is { } id && HasUrlSource(id)
        ? "This module is linked to an OpenAPI URL source. A manual endpoint is not part of that document, so a reimport can leave it out of sync or remove it."
        : "";

    public bool HasNewEndpointWarning => NewEndpointWarning.Length > 0;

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
            var tree = await _apiClient.GetApikerTreeAsync(IsSortedDescending);
            if (tree is null)
            {
                SetStatus("Failed to load the Apiker tree.", true);
                return;
            }

            await ReadWorkspaceAsync(tree);
            ShowWorkspace();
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

    /// <summary>Reads one module again. A slower answer for a module that is no longer selected only updates the tree.</summary>
    private async Task LoadDetailAsync(string moduleId)
    {
        var detail = await _apiClient.GetApikerModuleAsync(moduleId);
        if (detail is null)
        {
            SetStatus("Failed to load the module.", true);
            return;
        }

        _moduleDetails[moduleId] = detail;
        RefreshRequestRows();
        if (string.Equals(SelectedModule?.Id, moduleId, StringComparison.Ordinal)) ApplyDetail(detail);
        SyncTabs();
        RebuildTreeRows();
        RefreshEnvironments();
    }

    /// <summary>Shows a module's detail. Forms keep what is typed in them when nothing they show has changed.</summary>
    private void ApplyDetail(ApikerModuleDetailDto detail)
    {
        var content = JsonSerializer.Serialize(detail with { Requests = [] });
        var isUnchanged = _module?.Id == detail.Module.Id && content == _detailText;
        // Read before the forms change: what was typed waits in its tab.
        if (!isUnchanged) StashModuleDraft();
        _detailText = content;
        _module = detail.Module;
        _environmentsSource = detail.Environments;
        this.RaisePropertyChanged(nameof(HasModule));
        this.RaisePropertyChanged(nameof(ShowsModuleSettings));
        var parentId = isUnchanged ? GeneralParent?.Id : _module.ParentId;
        RebuildParentOptions();
        if (!isUnchanged)
        {
            ResetGeneral();
            ResetHeaders();
            ResetEnvironments();
            ApplySources(detail.SpecSources);
        }

        GeneralParent = ParentOptions.FirstOrDefault(option => option.Id == parentId) ?? ParentOptions[0];
        if (!isUnchanged) RestoreModuleDraft();
        this.RaisePropertyChanged(nameof(IsGeneralDirty));
        this.RaisePropertyChanged(nameof(HasSourceSection));
        if (!HasSourceSection && IsSourceSection) SelectedSection = "general";
        RebuildRequestRows(detail.Requests);
    }

    /// <summary>
    /// Every module except the selected one and its descendants, so the tree's
    /// parent rule is not offered a move the backend would refuse.
    /// </summary>
    private void RebuildParentOptions()
    {
        ParentOptions.Clear();
        ParentOptions.Add(new ApikerParentOption(null, "Root"));
        if (SelectedModule is null) return;

        var skipping = false;
        var skipDepth = 0;
        foreach (var row in ApikerTreeRow.Flatten(_moduleTree))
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

        _headersText = HeadersText();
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

        _environmentsText = EnvironmentsText();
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

            _module = updated;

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

            _headersText = HeadersText();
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

            _environmentsText = EnvironmentsText();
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
        foreach (var request in requests) RequestRows.Add(_requestRowsById[request.Id]);
        if (selectedId is not null && RequestRows.FirstOrDefault(row => row.Id == selectedId) is { } selected) SelectedRequest = selected;
    }

    private void OpenNewEndpoint() => OpenNewEndpoint(_module?.Id, "");

    private void OpenNewEndpoint(string? moduleId, string folder)
    {
        NewEndpointModuleId = moduleId;
        NewEndpointMethod = "GET";
        NewEndpointPath = "";
        NewEndpointName = "";
        NewEndpointFolder = folder;
        IsNewEndpointOpen = true;
    }

    public void CancelNewEndpoint() => IsNewEndpointOpen = false;

    private async Task CreateEndpointAsync()
    {
        if (NewEndpointModuleId is not { } moduleId) return;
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
                moduleId,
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
            ShowFolder(moduleId, NewEndpointFolder);
        }
        finally
        {
            Busy = false;
        }

        await LoadDetailAsync(moduleId);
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
