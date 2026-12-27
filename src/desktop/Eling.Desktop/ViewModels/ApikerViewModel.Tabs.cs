using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The open tabs, and the unsaved module edits that wait in them.</summary>
public partial class ApikerViewModel
{
    private ApikerTab? _activeTab;
    private string _headersText = "";
    private string _environmentsText = "";
    private string? _highlightedModuleId;

    public ObservableCollection<ApikerTab> Tabs { get; } = [];

    public bool HasTabs => Tabs.Count > 0;

    public ApikerTab? ActiveTab
    {
        get => _activeTab;
        private set
        {
            if (ReferenceEquals(_activeTab, value)) return;
            if (_activeTab is not null) _activeTab.IsActive = false;
            this.RaiseAndSetIfChanged(ref _activeTab, value);
            if (value is null) return;
            value.IsActive = true;
            _highlightedModuleId = null;
            if (value.IsModule) SelectedSection = value.Section;
        }
    }

    public void ActivateTab(ApikerTab? tab)
    {
        if (tab is null) return;
        if (tab.IsModule)
        {
            if (FindModule(tab.Id) is not { } row) return;
            SelectedRequest = null;
            SelectedModule = row;
            ActiveTab = tab;
        }
        else if (tab.Request is { } request)
        {
            SelectedModule = request.Request.ModuleId.Length == 0 ? null : FindModule(request.Request.ModuleId);
            SelectedRequest = request;
            ActiveTab = tab;
        }

        SyncTreeSelection();
    }

    /// <summary>Closes a tab. A module with unsaved edits asks first.</summary>
    public void CloseTab(ApikerTab? tab)
    {
        if (tab is null) return;
        if (!tab.IsModule || !HasUnsavedEdits(tab))
        {
            RemoveTab(tab);
            return;
        }

        Dialog.Open(new ApikerDialogSpec
        {
            Title = $"Close {tab.Name}?",
            Message = "Its settings have changes that are not saved.",
            ConfirmText = "Discard changes",
            IsDanger = true,
            Confirm = _ =>
            {
                RemoveTab(tab);
                return System.Threading.Tasks.Task.FromResult<string?>(null);
            }
        });
    }

    private ApikerTab OpenRequestTab(ApikerRequestRow request)
    {
        var tab = Tabs.FirstOrDefault(item => item.IsRequest && item.Id == request.Id);
        if (tab is null)
        {
            tab = new ApikerTab(ApikerTabKind.Request, request.Id, request.DisplayName, request);
            Tabs.Add(tab);
            this.RaisePropertyChanged(nameof(HasTabs));
        }

        tab.Name = request.DisplayName;
        tab.Request = request;
        return tab;
    }

    private ApikerTab OpenModuleTab(ApikerTreeRow row)
    {
        var tab = Tabs.FirstOrDefault(item => item.IsModule && item.Id == row.Id);
        if (tab is not null) return tab;
        tab = new ApikerTab(ApikerTabKind.Module, row.Id, row.Name);
        Tabs.Add(tab);
        this.RaisePropertyChanged(nameof(HasTabs));
        return tab;
    }

    private void RemoveTab(ApikerTab tab)
    {
        if (!Tabs.Remove(tab)) return;
        this.RaisePropertyChanged(nameof(HasTabs));
        if (ReferenceEquals(tab, _panelTab)) _panelTab = null;
        if (tab.IsModule && _module?.Id == tab.Id) DiscardModuleEdits();
        if (!ReferenceEquals(tab, ActiveTab)) return;

        ActiveTab = null;
        if (Tabs.LastOrDefault() is { } last)
        {
            ActivateTab(last);
            return;
        }

        SelectedRequest = null;
        SelectedModule = null;
        SyncTreeSelection();
    }

    /// <summary>After a read, tabs take the new names and those whose target is gone close.</summary>
    private void SyncTabs()
    {
        var modules = ApikerTreeRow.Flatten(_moduleTree);
        foreach (var tab in Tabs.ToList())
        {
            if (tab.IsModule)
            {
                if (modules.FirstOrDefault(row => row.Id == tab.Id) is { } module) tab.Name = module.Name;
                else RemoveTab(tab);
            }
            else if (_requestRowsById.TryGetValue(tab.Id, out var request))
            {
                tab.Name = request.DisplayName;
                tab.Request = request;
                if (ReferenceEquals(tab, _panelTab)) SelectedRequest = request;
            }
            else
            {
                RemoveTab(tab);
            }
        }
    }

    private void SyncTreeSelection()
    {
        _suppressTreeSelection = true;
        try
        {
            SelectedTreeRow = _highlightedModuleId is { } module
                ? ModuleRows.FirstOrDefault(row => row.IsModule && row.Id == module)
                : SelectedRequest is { } request
                ? ModuleRows.FirstOrDefault(row => row.IsRequest && row.Id == request.Id)
                : ModuleRows.FirstOrDefault(row => row.IsModule && row.Id == SelectedModule?.Id);
        }
        finally
        {
            _suppressTreeSelection = false;
        }
    }

    private bool HasUnsavedEdits(ApikerTab tab) =>
        tab.ModuleDraft is not null || (_module?.Id == tab.Id && !CaptureModuleDraft().IsEmpty);

    private ApikerTab? FindModuleTab() => Tabs.FirstOrDefault(tab => tab.IsModule && tab.Id == _module?.Id);

    private string HeadersText() => JsonSerializer.Serialize(HeaderDrafts.Select(draft => draft.ToDto()));

    private string EnvironmentsText() => JsonSerializer.Serialize(EnvironmentDrafts.Select(draft => draft.ToDto()));

    private ApikerModuleDraft CaptureModuleDraft()
    {
        if (_module is not { } module) return new ApikerModuleDraft();
        return new ApikerModuleDraft
        {
            HasGeneral = GeneralName != module.Name
                || GeneralDescription != (module.Description ?? "")
                || GeneralParent?.Id != module.ParentId,
            Name = GeneralName,
            Description = GeneralDescription,
            ParentId = GeneralParent?.Id,
            Headers = HeadersText() == _headersText ? null : HeaderDrafts.ToList(),
            Environments = EnvironmentsText() == _environmentsText ? null : EnvironmentDrafts.ToList(),
            Sources = SourceRows.Where(row => row.EditingName || row.EditingUrl).ToList(),
            HasSchedule = ScheduleDirty,
            ScheduleEnabled = ScheduleEnabled,
            ScheduleInterval = ScheduleInterval
        };
    }

    /// <summary>Keeps what was typed before the forms show something else.</summary>
    private void StashModuleDraft()
    {
        if (FindModuleTab() is not { } tab) return;
        var draft = CaptureModuleDraft();
        if (!draft.IsEmpty) tab.ModuleDraft = draft;
    }

    private void RestoreModuleDraft()
    {
        if (FindModuleTab() is not { ModuleDraft: { } draft } tab) return;
        tab.ModuleDraft = null;
        if (draft.HasGeneral)
        {
            GeneralName = draft.Name;
            GeneralDescription = draft.Description;
            GeneralParent = ParentOptions.FirstOrDefault(option => option.Id == draft.ParentId) ?? GeneralParent;
        }

        if (draft.Headers is { } headers)
        {
            HeaderDrafts.Clear();
            foreach (var header in headers) HeaderDrafts.Add(header);
        }

        if (draft.Environments is { } environments)
        {
            EnvironmentDrafts.Clear();
            foreach (var environment in environments) EnvironmentDrafts.Add(environment);
            RefreshMutationGuard();
        }

        foreach (var edited in draft.Sources)
        {
            if (SourceRows.FirstOrDefault(row => row.Id == edited.Id) is not { } row) continue;
            row.NameDraft = edited.NameDraft;
            row.UrlDraft = edited.UrlDraft;
            row.EditingName = edited.EditingName;
            row.EditingUrl = edited.EditingUrl;
        }

        if (draft.HasSchedule)
        {
            ScheduleEnabled = draft.ScheduleEnabled;
            ScheduleInterval = draft.ScheduleInterval;
        }
    }

    private void DiscardModuleEdits()
    {
        ResetGeneral();
        ResetHeaders();
        ResetEnvironments();
        ApplySources(_moduleDetails.GetValueOrDefault(_module!.Id)?.SpecSources ?? []);
    }
}
