using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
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
    private ApikerTreeRow? _selectedTreeRow;
    private IReadOnlyList<ApikerModuleNodeDto> _moduleTree = [];
    private readonly HashSet<string> _collapsedModules = new(StringComparer.Ordinal);
    private bool _suppressTreeSelection;
    private string _requestMethodDraft = "GET";
    private string _requestPathDraft = "";
    private string _requestBodyDraft = "";
    private string _responseText = "";
    private bool _hasResponse;
    private bool _isBinaryResponse;
    private bool _isImageResponse;
    private bool _isPdfResponse;
    private bool _responseBodyTruncated;
    private string _responseContentType = "";
    private string _downloadFileName = "";
    private byte[]? _responseBytes;
    private static readonly TimeSpan PresetAutosaveDelay = TimeSpan.FromMilliseconds(600);
    private ApikerPresetRow? _selectedPreset;
    private string _newPresetName = "";
    private bool _suppressPresetAutosave;
    private CancellationTokenSource? _presetAutosave;
    private readonly SemaphoreSlim _presetSaveGate = new(1, 1);
    private string? _conflictedPresetId;
    private bool _showPresetNameDialog;
    private string _presetNameDialogTitle = "";
    private string _presetNameDraft = "";
    private bool _presetNameDialogBusy;
    private string? _presetNameDialogFailure;
    private ApikerPresetRow? _presetDialogTarget;
    private bool _presetDialogDuplicates;
    private bool _showDeletePresetDialog;
    private ApikerPresetRow? _presetToDelete;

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
        CancelRequestPathCommand = ReactiveCommand.Create(ResetRequestDrafts);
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
            if (value is not null)
            {
                PendingDetailLoad = LoadDetailAsync(value.Id);
            }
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
            if (value.IsRequest)
            {
                SelectedRequest = value.Request;
                return;
            }

            SelectedModule = value;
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
            SelectedPreset = null;
            PresetRows.Clear();
            ResetRequestDrafts();
            if (value is not null) PendingPresetLoad = LoadPresetsAsync(value.Id);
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
        set
        {
            if (_requestBodyDraft == value) return;
            this.RaiseAndSetIfChanged(ref _requestBodyDraft, value);
            SchedulePresetAutosave();
        }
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

    /// <summary>True when the run returned a binary body rather than text.</summary>
    public bool IsBinaryResponse
    {
        get => _isBinaryResponse;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBinaryResponse, value);
            this.RaisePropertyChanged(nameof(HasBinaryResponse));
        }
    }

    /// <summary>True when the binary body is there to preview or save.</summary>
    public bool HasBinaryResponse => IsBinaryResponse && ResponseBytes is { Length: > 0 };

    /// <summary>The image bytes the preview decodes; null for a non-image body.</summary>
    public byte[]? ResponseImageBytes => IsImageResponse ? ResponseBytes : null;

    /// <summary>The binary body's exact bytes, decoded from the base64 the run returned.</summary>
    public byte[]? ResponseBytes
    {
        get => _responseBytes;
        private set
        {
            this.RaiseAndSetIfChanged(ref _responseBytes, value);
            this.RaisePropertyChanged(nameof(HasBinaryResponse));
            this.RaisePropertyChanged(nameof(ResponseImageBytes));
            this.RaisePropertyChanged(nameof(ResponseSizeText));
        }
    }

    /// <summary>The response's Content-Type as sent, parameters kept; empty when absent.</summary>
    public string ResponseContentType
    {
        get => _responseContentType;
        private set => this.RaiseAndSetIfChanged(ref _responseContentType, value);
    }

    public bool IsImageResponse
    {
        get => _isImageResponse;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isImageResponse, value);
            this.RaisePropertyChanged(nameof(ResponseImageBytes));
        }
    }

    public bool IsPdfResponse
    {
        get => _isPdfResponse;
        private set => this.RaiseAndSetIfChanged(ref _isPdfResponse, value);
    }

    public bool ResponseBodyTruncated
    {
        get => _responseBodyTruncated;
        private set => this.RaiseAndSetIfChanged(ref _responseBodyTruncated, value);
    }

    /// <summary>The body size a person can read: 12 B, 1.5 KB, 2.3 MB.</summary>
    public string ResponseSizeText => ResponseBytes is { } bytes ? FormatBytes(bytes.Length) : "";

    /// <summary>The name a download gets: the server's, else one made from the type and status.</summary>
    public string DownloadFileName
    {
        get => _downloadFileName;
        private set => this.RaiseAndSetIfChanged(ref _downloadFileName, value);
    }

    /// <summary>The selected request's saved presets; two requests never share them.</summary>
    public ObservableCollection<ApikerPresetRow> PresetRows { get; } = [];

    /// <summary>The preset whose inputs the panel is editing; null means the request's own.</summary>
    public ApikerPresetRow? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (ReferenceEquals(_selectedPreset, value)) return;
            this.RaiseAndSetIfChanged(ref _selectedPreset, value);
            this.RaisePropertyChanged(nameof(HasSelectedPreset));
            // Selecting reloads the panel, so the edits in conflict are gone.
            SetPresetConflict(null);
            if (value is not null) ApplyPresetInputs(value.Preset);
        }
    }

    public bool HasSelectedPreset => SelectedPreset is not null;

    /// <summary>The selected preset was changed elsewhere, so the last save was refused.</summary>
    public bool HasPresetConflict => _conflictedPresetId is not null && SelectedPreset?.Id == _conflictedPresetId;

    /// <summary>The name typed for a new preset of the selected request.</summary>
    public string NewPresetName
    {
        get => _newPresetName;
        set => this.RaiseAndSetIfChanged(ref _newPresetName, value);
    }

    public bool ShowPresetNameDialog
    {
        get => _showPresetNameDialog;
        private set => this.RaiseAndSetIfChanged(ref _showPresetNameDialog, value);
    }

    public string PresetNameDialogTitle
    {
        get => _presetNameDialogTitle;
        private set => this.RaiseAndSetIfChanged(ref _presetNameDialogTitle, value);
    }

    public string PresetNameDraft
    {
        get => _presetNameDraft;
        set => this.RaiseAndSetIfChanged(ref _presetNameDraft, value);
    }

    public bool PresetNameDialogBusy
    {
        get => _presetNameDialogBusy;
        private set => this.RaiseAndSetIfChanged(ref _presetNameDialogBusy, value);
    }

    public string? PresetNameDialogFailure
    {
        get => _presetNameDialogFailure;
        private set
        {
            this.RaiseAndSetIfChanged(ref _presetNameDialogFailure, value);
            this.RaisePropertyChanged(nameof(HasPresetNameDialogFailure));
        }
    }

    public bool HasPresetNameDialogFailure => !string.IsNullOrEmpty(PresetNameDialogFailure);

    public bool ShowDeletePresetDialog
    {
        get => _showDeletePresetDialog;
        private set => this.RaiseAndSetIfChanged(ref _showDeletePresetDialog, value);
    }

    public string DeletePresetText => _presetToDelete is null ? "" : $"Delete the preset {_presetToDelete.Name}?";

    /// <summary>The preset list read in flight, so callers can await it.</summary>
    public Task? PendingPresetLoad { get; private set; }

    /// <summary>The debounced autosave in flight, so tests can await the last edit.</summary>
    public Task? PendingPresetAutosave { get; private set; }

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
            _moduleTree = tree;
            RebuildTreeRows();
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
            if (!row.IsRequest && row.Id == id) return row;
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
            // Request rows are not modules and cannot be a parent.
            if (row.IsRequest) continue;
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

        // The selected module's requests live under its tree row.
        RebuildTreeRows();
    }

    /// <summary>
    /// Rebuilds the tree list from the last loaded module tree, nesting the
    /// selected module's requests under it (the dashboard's layout) and keeping
    /// the current module or request selected across the rebuild.
    /// </summary>
    private void RebuildTreeRows()
    {
        _suppressTreeSelection = true;
        try
        {
            ModuleRows.Clear();
            foreach (var row in ApikerTreeRow.Flatten(_moduleTree))
            {
                row.IsExpanded = !_collapsedModules.Contains(row.Id);
                row.CanExpand = row.Id == SelectedModule?.Id && RequestRows.Count > 0;
                ModuleRows.Add(row);
                if (!row.IsExpanded || !row.CanExpand) continue;
                foreach (var request in RequestRows)
                {
                    ModuleRows.Add(ApikerTreeRow.ForRequest(request, row.Depth + 1));
                }
            }

            SelectedTreeRow = SelectedRequest is { } selected
                ? ModuleRows.FirstOrDefault(row => row.Request?.Id == selected.Id)
                : ModuleRows.FirstOrDefault(row => !row.IsRequest && row.Id == SelectedModule?.Id);
        }
        finally
        {
            _suppressTreeSelection = false;
        }
    }

    /// <summary>Opens or closes one module row; the requests under it follow.</summary>
    private void ToggleModule(ApikerTreeRow? row)
    {
        if (row is null || row.IsRequest) return;
        if (!_collapsedModules.Remove(row.Id))
        {
            _collapsedModules.Add(row.Id);
        }

        RebuildTreeRows();
    }

    /// <summary>The panel's drafts return to the stored step; Cancel and a reload use it.</summary>
    private void ResetRequestDrafts()
    {
        _suppressPresetAutosave = true;
        try
        {
            var step = SelectedRequest is { Request.Steps.Count: > 0 } request ? request.Request.Steps[0] : null;
            RequestMethodDraft = step?.Method.ToUpperInvariant() ?? "GET";
            RequestPathDraft = step?.PathOrUrl ?? "";
            RequestBodyDraft = step?.Body ?? "";
            ClearQueryRows();
            foreach (var row in ApikerQueryRow.Parse(step?.PathOrUrl)) AddQueryRow(row);
            ClearResponse();
        }
        finally
        {
            _suppressPresetAutosave = false;
        }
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

            SetResponse(result);
            SetStatus(
                result.Error is null ? $"Sent: HTTP {result.StatusCode} {result.ReasonPhrase}." : result.Error,
                result.Error is not null || !result.Ok);
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// Writes the binary body's exact bytes to the file the user chose. The view
    /// opens the save dialog; the page only writes what it already holds.
    /// </summary>
    public async Task<bool> SaveResponseToFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        if (ResponseBytes is not { Length: > 0 } bytes)
        {
            SetStatus("There is no binary response body to save.", true);
            return false;
        }

        try
        {
            await File.WriteAllBytesAsync(filePath, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogError(ex, "Could not save the binary Apiker response to {Path}", filePath);
            SetStatus($"Could not save the response: {ex.Message}", true);
            return false;
        }

        SetStatus($"Saved {Path.GetFileName(filePath)}.", false);
        return true;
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
            lines.Add(result.BodyBase64 is null
                ? "Binary body, not shown."
                : "Binary body - preview and download below.");
        }
        else
        {
            lines.Add(result.Body ?? "");
        }

        if (result.BodyTruncated) lines.Add("(the body was truncated at the response cap)");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Stores one run's outcome: the text view plus the binary viewer's state.</summary>
    private void SetResponse(ApikerRunResult result)
    {
        ResponseText = FormatResponse(result);
        HasResponse = true;
        ResponseBodyTruncated = result.BodyTruncated;
        IsBinaryResponse = result.IsBinary;
        if (!result.IsBinary)
        {
            ClearBinaryResponse();
            return;
        }

        var contentType = HeaderValue(result.Headers, "content-type") ?? "";
        ResponseContentType = contentType;
        IsImageResponse = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        IsPdfResponse = string.Equals(
            contentType.Split(';')[0].Trim(), "application/pdf", StringComparison.OrdinalIgnoreCase);
        DownloadFileName = DownloadFileNameFor(
            HeaderValue(result.Headers, "content-disposition"), contentType, result.StatusCode);
        ResponseBytes = DecodeBase64(result.BodyBase64);
    }

    /// <summary>Empties the response panel; a reload or Cancel of the request drafts uses it.</summary>
    private void ClearResponse()
    {
        ResponseText = "";
        HasResponse = false;
        IsBinaryResponse = false;
        ClearBinaryResponse();
    }

    private void ClearBinaryResponse()
    {
        ResponseBytes = null;
        ResponseContentType = "";
        IsImageResponse = false;
        IsPdfResponse = false;
        ResponseBodyTruncated = false;
        DownloadFileName = "";
    }

    /// <summary>The exact bytes the base64 spells; null when absent or not valid base64.</summary>
    private byte[]? DecodeBase64(string? bodyBase64)
    {
        if (string.IsNullOrEmpty(bodyBase64)) return null;
        try
        {
            return Convert.FromBase64String(bodyBase64);
        }
        catch (FormatException ex)
        {
            _logger.LogWarning(ex, "Could not decode the binary Apiker response body");
            return null;
        }
    }

    /// <summary>One header's value, case-insensitive; null when absent or blank.</summary>
    private static string? HeaderValue(IReadOnlyDictionary<string, string> headers, string name)
    {
        foreach (var pair in headers)
        {
            if (!string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) continue;
            var trimmed = pair.Value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        return null;
    }

    /// <summary>A byte count a person can read: 12 B, 1.5 KB, 256 KB, 2.3 MB.</summary>
    private static string FormatBytes(long count)
    {
        if (count < 1024) return $"{count} B";
        string[] units = ["KB", "MB", "GB", "TB"];
        double value = count / 1024d;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value >= 100 ? $"{Math.Round(value)} {units[unit]}" : $"{value:0.#} {units[unit]}";
    }

    private static readonly Dictionary<string, string> DownloadExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["application/gzip"] = "gz",
        ["application/json"] = "json",
        ["application/pdf"] = "pdf",
        ["application/x-gzip"] = "gz",
        ["application/x-tar"] = "tar",
        ["application/xml"] = "xml",
        ["application/zip"] = "zip",
        ["text/css"] = "css",
        ["text/csv"] = "csv",
        ["text/html"] = "html",
        ["text/plain"] = "txt",
    };

    /// <summary>The name a download gets: the server's, else one made from the type and status.</summary>
    private static string DownloadFileNameFor(string? contentDisposition, string? contentType, int statusCode)
    {
        var disposition = contentDisposition ?? "";
        var star = Regex.Match(disposition, @"filename\*\s*=\s*(?:UTF-8'')?([^;]+)", RegexOptions.IgnoreCase);
        var plain = Regex.Match(disposition, @"filename\s*=\s*""?([^"";]+)""?", RegexOptions.IgnoreCase);
        var named = (star.Success ? star.Groups[1].Value : plain.Success ? plain.Groups[1].Value : "").Trim();
        if (named.Length > 0) return Uri.UnescapeDataString(named);

        var type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        if (!DownloadExtensions.TryGetValue(type, out var extension))
        {
            extension = type.StartsWith("image/", StringComparison.Ordinal)
                ? type["image/".Length..].Split('+')[0]
                : "bin";
        }

        return $"response-{statusCode}.{extension}";
    }

    // ---- Presets -----------------------------------------------------------------

    private void AddQueryRow(ApikerQueryRow row)
    {
        row.PropertyChanged += OnQueryRowChanged;
        QueryRows.Add(row);
    }

    private void ClearQueryRows()
    {
        foreach (var row in QueryRows) row.PropertyChanged -= OnQueryRowChanged;
        QueryRows.Clear();
    }

    private void OnQueryRowChanged(object? sender, PropertyChangedEventArgs args) => SchedulePresetAutosave();

    /// <summary>Reads one request's presets; a slower answer for another request is dropped.</summary>
    private async Task LoadPresetsAsync(string requestId)
    {
        var presets = await _apiClient.GetApikerPresetsAsync(requestId);
        if (!string.Equals(SelectedRequest?.Id, requestId, StringComparison.Ordinal)) return;
        var selectedId = _selectedPreset?.Id;
        PresetRows.Clear();
        foreach (var preset in presets ?? []) PresetRows.Add(new ApikerPresetRow(preset));
        if (selectedId is not null)
        {
            SelectedPreset = PresetRows.FirstOrDefault(row => row.Id == selectedId);
        }
    }

    /// <summary>Fills the panel drafts from a preset's saved inputs, without autosaving the fill itself.</summary>
    private void ApplyPresetInputs(ApikerPresetDto preset)
    {
        _suppressPresetAutosave = true;
        try
        {
            var inputs = ApikerPanelInputs.Parse(preset.Inputs);
            RequestBodyDraft = inputs.Body ?? "";
            var step = SelectedRequest is { Request.Steps.Count: > 0 } request ? request.Request.Steps[0] : null;
            ClearQueryRows();
            var names = new List<string>();
            foreach (var row in ApikerQueryRow.Parse(step?.PathOrUrl))
            {
                names.Add(row.Name);
                if (inputs.Query.TryGetValue(row.Name, out var value)) row.Value = value;
                row.IsEnabled = !inputs.Off.Contains(row.Name);
                AddQueryRow(row);
            }

            // A preset may name parameters the stored path no longer has.
            foreach (var pair in inputs.Query.Where(pair => !names.Contains(pair.Key)))
            {
                AddQueryRow(new ApikerQueryRow(pair.Key, pair.Value) { IsEnabled = !inputs.Off.Contains(pair.Key) });
            }
        }
        finally
        {
            _suppressPresetAutosave = false;
        }
    }

    private string CurrentPresetInputs() => ApikerPanelInputs.ToJson(RequestBodyDraft, QueryRows);

    /// <summary>Restarts the debounce: only the last edit of a burst reaches the server.</summary>
    private void SchedulePresetAutosave()
    {
        if (_suppressPresetAutosave || SelectedPreset is not { } preset) return;
        _presetAutosave?.Cancel();
        _presetAutosave?.Dispose();
        _presetAutosave = new CancellationTokenSource();
        // Captured now: after the delay the panel may already show another preset.
        PendingPresetAutosave = AutosavePresetAsync(preset, CurrentPresetInputs(), _presetAutosave.Token);
    }

    private async Task AutosavePresetAsync(ApikerPresetRow preset, string inputs, CancellationToken token)
    {
        try
        {
            await Task.Delay(PresetAutosaveDelay, token);
        }
        catch (TaskCanceledException)
        {
            // A newer edit replaced this one; it saves instead.
            return;
        }

        // One write at a time: overlapping saves would send the same version
        // and make the second one conflict with the first.
        await _presetSaveGate.WaitAsync();
        try
        {
            if (token.IsCancellationRequested) return;
            await WritePresetInputsAsync(preset, inputs, preset.Preset.UpdatedAt);
        }
        finally
        {
            _presetSaveGate.Release();
        }
    }

    private async Task WritePresetInputsAsync(ApikerPresetRow preset, string inputs, DateTimeOffset? expectedUpdatedAt)
    {
        var result = await _apiClient.UpdateApikerPresetAsync(
            preset.Id, inputs: inputs, expectedUpdatedAt: expectedUpdatedAt);
        if (result.IsConflict)
        {
            SetPresetConflict(preset.Id);
            SetStatus("This preset changed elsewhere.", true);
            return;
        }

        if (result.Preset is null)
        {
            SetStatus("Failed to save the preset.", true);
            return;
        }

        preset.Apply(result.Preset);
        SetPresetConflict(null);
        SetStatus("Preset saved.", false);
    }

    private void SetPresetConflict(string? presetId)
    {
        _conflictedPresetId = presetId;
        this.RaisePropertyChanged(nameof(HasPresetConflict));
    }

    /// <summary>Resolves a conflict by dropping the local edits for the stored copy.</summary>
    private async Task TakeServerPresetAsync()
    {
        if (SelectedPreset is not { } preset || SelectedRequest is not { } request) return;
        _presetAutosave?.Cancel();
        var presets = await _apiClient.GetApikerPresetsAsync(request.Id);
        if (!ReferenceEquals(SelectedPreset, preset)) return;
        if (presets?.FirstOrDefault(item => item.Id == preset.Id) is not { } server)
        {
            SetStatus("Failed to read the server version.", true);
            return;
        }

        preset.Apply(server);
        ApplyPresetInputs(server);
        SetPresetConflict(null);
        SetStatus("Loaded the server version.", false);
    }

    /// <summary>Resolves a conflict by overwriting the stored copy with the local edits.</summary>
    private async Task KeepMinePresetAsync()
    {
        if (SelectedPreset is not { } preset) return;
        _presetAutosave?.Cancel();
        var inputs = CurrentPresetInputs();
        await _presetSaveGate.WaitAsync();
        try
        {
            await WritePresetInputsAsync(preset, inputs, expectedUpdatedAt: null);
        }
        finally
        {
            _presetSaveGate.Release();
        }
    }

    private async Task SavePresetAsync()
    {
        if (SelectedRequest is not { } request) return;
        var name = NewPresetName.Trim();
        if (name.Length == 0)
        {
            SetStatus("Name the preset first.", true);
            return;
        }

        var saved = await _apiClient.CreateApikerPresetAsync(request.Id, name, CurrentPresetInputs());
        if (saved is null)
        {
            SetStatus("Failed to save the preset.", true);
            return;
        }

        NewPresetName = "";
        await LoadPresetsAsync(request.Id);
        SelectedPreset = PresetRows.FirstOrDefault(row => row.Id == saved.Id);
        SetStatus($"Saved the preset {saved.Name}.", false);
    }

    /// <summary>Opens the one name dialog; it renames or duplicates depending on the target.</summary>
    private void OpenPresetNameDialog(ApikerPresetRow? preset, bool duplicates)
    {
        if (preset is null) return;
        _presetDialogTarget = preset;
        _presetDialogDuplicates = duplicates;
        PresetNameDialogTitle = duplicates ? $"Duplicate {preset.Name}" : $"Rename {preset.Name}";
        PresetNameDraft = duplicates ? $"{preset.Name} (copy)" : preset.Name;
        PresetNameDialogFailure = null;
        ShowPresetNameDialog = true;
    }

    private async Task ConfirmPresetNameAsync()
    {
        if (_presetDialogTarget is not { } preset) return;
        var name = PresetNameDraft.Trim();
        if (name.Length == 0)
        {
            PresetNameDialogFailure = "A preset needs a name.";
            return;
        }

        PresetNameDialogBusy = true;
        try
        {
            var updated = _presetDialogDuplicates
                ? await _apiClient.DuplicateApikerPresetAsync(preset.Id, name)
                : (await _apiClient.UpdateApikerPresetAsync(preset.Id, name: name)).Preset;
            if (updated is null)
            {
                PresetNameDialogFailure = "Failed to save the preset.";
                return;
            }

            ShowPresetNameDialog = false;
            if (SelectedRequest is { } request) await LoadPresetsAsync(request.Id);
            SetStatus(_presetDialogDuplicates ? $"Duplicated the preset as {updated.Name}." : "Preset renamed.", false);
        }
        finally
        {
            PresetNameDialogBusy = false;
        }
    }

    private void OpenDeletePresetDialog(ApikerPresetRow? preset)
    {
        if (preset is null) return;
        _presetToDelete = preset;
        this.RaisePropertyChanged(nameof(DeletePresetText));
        ShowDeletePresetDialog = true;
    }

    private async Task ConfirmDeletePresetAsync()
    {
        if (_presetToDelete is not { } preset) return;
        if (!await _apiClient.DeleteApikerPresetAsync(preset.Id))
        {
            SetStatus("Failed to delete the preset.", true);
            return;
        }

        ShowDeletePresetDialog = false;
        _presetToDelete = null;
        if (SelectedPreset?.Id == preset.Id) SelectedPreset = null;
        if (SelectedRequest is { } request) await LoadPresetsAsync(request.Id);
        SetStatus("Preset deleted.", false);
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
