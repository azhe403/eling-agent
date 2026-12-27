using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The preset strip: choosing, autosaving, conflicts, renaming and deleting.</summary>
public partial class ApikerViewModel
{
    private static readonly TimeSpan PresetAutosaveDelay = TimeSpan.FromMilliseconds(600);

    private readonly Dictionary<string, CancellationTokenSource> _autosaveSources = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _presetSaveGate = new(1, 1);
    private readonly HashSet<string> _conflictSet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedSet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _savingSet = new(StringComparer.Ordinal);
    private readonly HashSet<string> _savedSet = new(StringComparer.Ordinal);
    private ApikerPresetRow? _selectedPreset;
    private string _newPresetName = "";
    private bool _suppressPresetAutosave;
    private bool _showPresetNameDialog;
    private string _presetNameDialogTitle = "";
    private string _presetNameDraft = "";
    private bool _presetNameDialogBusy;
    private string? _presetNameDialogFailure;
    private ApikerPresetRow? _presetDialogTarget;
    private bool _presetDialogDuplicates;
    private bool _showDeletePresetDialog;
    private ApikerPresetRow? _presetToDelete;

    /// <summary>The selected request's saved presets; two requests never share them.</summary>
    public ObservableCollection<ApikerPresetRow> PresetRows { get; } = [];

    /// <summary>The preset whose inputs the panel is editing; null means the request's own.</summary>
    public ApikerPresetRow? SelectedPreset
    {
        get => _selectedPreset;
        set
        {
            if (ReferenceEquals(_selectedPreset, value)) return;
            var previous = _selectedPreset;
            if (previous is null)
            {
                if (_panelTab is not null) _panelTab.OwnInputs = CaptureInputs();
            }
            else
            {
                // Its edits leave the panel here, so there is nothing left to resolve.
                previous.IsSelected = false;
                _conflictSet.Remove(previous.Id);
            }

            _selectedPreset = value;
            if (_panelTab is not null) _panelTab.Preset = value;
            if (value is not null)
            {
                value.IsSelected = true;
                ShowPresetInputs(value);
            }
            else
            {
                ApplyInputs(_panelTab?.OwnInputs ?? ApikerPanelInputs.FromStep(Step));
            }

            this.RaisePropertyChanged();
            RaisePanel();
        }
    }

    public bool HasSelectedPreset => SelectedPreset is not null;

    public bool IsRequestInputsShown => SelectedPreset is null;

    /// <summary>The selected preset was changed elsewhere, so the last save was refused.</summary>
    public bool HasPresetConflict => SelectedPreset is { } preset && _conflictSet.Contains(preset.Id);

    public bool HasPresetSaveFailure => SelectedPreset is { } preset && _failedSet.Contains(preset.Id);

    public string PresetStatusText => SelectedPreset is not { } preset ? ""
        : _savingSet.Contains(preset.Id) ? "Saving preset…"
        : _savedSet.Contains(preset.Id) ? "Preset saved."
        : "";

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

    private ApikerPanelInputs ParsePreset(ApikerPresetDto preset) =>
        ApikerPanelInputs.Parse(preset.Inputs, ex => _logger.LogWarning(ex, "Could not read the inputs of preset {Preset}", preset.Id));

    private void ShowPresetInputs(ApikerPresetRow preset)
    {
        ApplyInputs(ParsePreset(preset.Preset));
        if (_panelTab is not null) _panelTab.PresetBaseline = CaptureInputs().ToJson();
    }

    /// <summary>Reads one request's presets; a slower answer for another request is dropped.</summary>
    private async Task LoadPresetsAsync(string requestId)
    {
        var presets = await _apiClient.GetApikerPresetsAsync(requestId);
        if (presets is null || !string.Equals(SelectedRequest?.Id, requestId, StringComparison.Ordinal)) return;
        var held = _selectedPreset;
        var fresh = presets.FirstOrDefault(preset => preset.Id == held?.Id);
        PresetRows.Clear();
        foreach (var preset in presets) PresetRows.Add(preset.Id == held?.Id ? held! : new ApikerPresetRow(preset));
        if (held is null) return;
        if (fresh is null)
        {
            // Deleted elsewhere. What it showed stays in the panel.
            held.IsSelected = false;
            _selectedPreset = null;
            if (_panelTab is not null) _panelTab.Preset = null;
        }
        else if (CaptureInputs().ToJson() == _panelTab?.PresetBaseline)
        {
            var isNewer = fresh.UpdatedAt != held.Preset.UpdatedAt;
            held.Apply(fresh);
            if (isNewer) ShowPresetInputs(held);
        }
        else if (fresh.UpdatedAt == held.Preset.UpdatedAt)
        {
            held.Apply(fresh);
        }

        RaisePanel();
    }

    /// <summary>Restarts the debounce of the shown preset: only the last edit of a burst reaches the server.</summary>
    private void SchedulePresetAutosave()
    {
        if (_suppressPresetAutosave || _selectedPreset is not { } preset) return;
        CancelAutosave(preset.Id);
        var source = new CancellationTokenSource();
        _autosaveSources[preset.Id] = source;
        _savedSet.Remove(preset.Id);
        // Captured now: after the delay the panel may already show something else.
        PendingPresetAutosave = AutosavePresetAsync(preset, CaptureInputs(), _panelTab, source.Token);
    }

    private void CancelAutosave(string presetId)
    {
        if (!_autosaveSources.Remove(presetId, out var source)) return;
        source.Cancel();
        source.Dispose();
    }

    private async Task AutosavePresetAsync(ApikerPresetRow preset, ApikerPanelInputs inputs, ApikerTab? tab, CancellationToken token)
    {
        try
        {
            await Task.Delay(PresetAutosaveDelay, token);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogDebug(ex, "A newer edit of preset {Preset} saves instead", preset.Id);
            return;
        }

        // One write at a time: overlapping saves would send the same version
        // and make the second one conflict with the first.
        await _presetSaveGate.WaitAsync();
        try
        {
            if (token.IsCancellationRequested) return;
            await WritePresetInputsAsync(preset, inputs, tab, preset.Preset.UpdatedAt);
        }
        finally
        {
            _presetSaveGate.Release();
        }
    }

    private async Task WritePresetInputsAsync(ApikerPresetRow preset, ApikerPanelInputs inputs, ApikerTab? tab, DateTimeOffset? expectedUpdatedAt)
    {
        _savingSet.Add(preset.Id);
        _failedSet.Remove(preset.Id);
        RaisePanel();
        var result = await _apiClient.UpdateApikerPresetAsync(
            preset.Id, inputs: inputs.ToJson(preset.Preset.Inputs), expectedUpdatedAt: expectedUpdatedAt);
        _savingSet.Remove(preset.Id);
        if (result.IsConflict)
        {
            _conflictSet.Add(preset.Id);
        }
        else if (result.Preset is null)
        {
            _failedSet.Add(preset.Id);
            SetStatus($"Failed to save the preset {preset.Name}.", true);
        }
        else
        {
            preset.Apply(result.Preset);
            _conflictSet.Remove(preset.Id);
            _savedSet.Add(preset.Id);
            if (tab is not null) tab.PresetBaseline = inputs.ToJson();
        }

        RaisePanel();
    }

    /// <summary>Resolves a conflict by dropping the local edits for the stored copy.</summary>
    private async Task TakeServerPresetAsync()
    {
        if (SelectedPreset is not { } preset || SelectedRequest is not { } request) return;
        CancelAutosave(preset.Id);
        var presets = await _apiClient.GetApikerPresetsAsync(request.Id);
        if (!ReferenceEquals(SelectedPreset, preset)) return;
        if (presets?.FirstOrDefault(item => item.Id == preset.Id) is not { } server)
        {
            SetStatus("Failed to read the server version.", true);
            return;
        }

        preset.Apply(server);
        _conflictSet.Remove(preset.Id);
        ShowPresetInputs(preset);
        RaisePanel();
    }

    /// <summary>Resolves a conflict by overwriting the stored copy with the local edits.</summary>
    private Task KeepMinePresetAsync() => SaveShownPresetAsync(overwrites: true);

    public Task RetryPresetSaveAsync() => SaveShownPresetAsync(overwrites: false);

    private async Task SaveShownPresetAsync(bool overwrites)
    {
        if (SelectedPreset is not { } preset) return;
        CancelAutosave(preset.Id);
        var inputs = CaptureInputs();
        var tab = _panelTab;
        await _presetSaveGate.WaitAsync();
        try
        {
            await WritePresetInputsAsync(preset, inputs, tab, overwrites ? null : preset.Preset.UpdatedAt);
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

        var saved = await _apiClient.CreateApikerPresetAsync(request.Id, name, CaptureInputs().ToJson(SelectedPreset?.Preset.Inputs));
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

    public void ClosePresetDialogs()
    {
        ShowPresetNameDialog = false;
        ShowDeletePresetDialog = false;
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
        CancelAutosave(preset.Id);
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
}
