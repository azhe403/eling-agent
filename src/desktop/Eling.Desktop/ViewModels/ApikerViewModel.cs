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
    }

    public ObservableCollection<ApikerTreeRow> ModuleRows { get; } = [];

    /// <summary>The General form's parent choices: every module except this one and its subtree.</summary>
    public ObservableCollection<ApikerParentOption> ParentOptions { get; } = [];

    public ObservableCollection<ApikerHeaderDraft> HeaderDrafts { get; } = [];

    public ObservableCollection<ApikerEnvironmentDraft> EnvironmentDrafts { get; } = [];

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
        }
    }

    public bool IsGeneralSection => SelectedSection == "general";
    public bool IsHeadersSection => SelectedSection == "headers";
    public bool IsEnvironmentsSection => SelectedSection == "environments";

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
            EnvironmentDrafts.Add(new ApikerEnvironmentDraft(environment, _module.Id));
        }
    }

    private void AddHeader() => HeaderDrafts.Add(new ApikerHeaderDraft());

    private void RemoveHeader(ApikerHeaderDraft? draft)
    {
        if (draft is not null) HeaderDrafts.Remove(draft);
    }

    private void AddEnvironment()
    {
        if (_module is null) return;
        EnvironmentDrafts.Add(new ApikerEnvironmentDraft(null, _module.Id));
    }

    private void RemoveEnvironment(ApikerEnvironmentDraft? draft)
    {
        if (draft is not null) EnvironmentDrafts.Remove(draft);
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

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }
}
