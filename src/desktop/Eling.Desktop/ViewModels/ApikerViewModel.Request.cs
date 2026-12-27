using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Eling.Core.Apiker;
using Eling.Desktop.Models;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The request card: what is typed for the request of the active tab, and its run.</summary>
public partial class ApikerViewModel
{
    private static readonly string[] MethodsWithBody = ["POST", "PUT", "PATCH", "DELETE"];

    private ApikerTab? _panelTab;
    private ApikerRequestRow? _selectedRequest;
    private string _requestMethodDraft = "GET";
    private string _requestPathDraft = "";
    private string _requestBodyDraft = "";
    private string? _bodyTypeText;
    private bool _isBodyWrapped = true;
    private Dictionary<string, string> _hiddenPathValues = [];

    /// <summary>The path parameters of the stored path.</summary>
    public ObservableCollection<ApikerPathRow> PathRows { get; } = [];

    /// <summary>The placeholders of the stored path, then the parameters added by hand.</summary>
    public ObservableCollection<ApikerQueryRow> QueryRows { get; } = [];

    public ObservableCollection<ApikerFormRow> FormRows { get; } = [];

    public ObservableCollection<ApikerEnvironmentChoice> EnvironmentChoices { get; } = [];

    public IReadOnlyList<ApikerBodyChoice> BodyChoices { get; } =
    [
        new(null, "Auto"),
        new("json", "JSON"),
        new("text", "Text"),
        new("urlencoded", "Form URL-encoded"),
        new("multipart", "Multipart form")
    ];

    /// <summary>The request whose panel is open; null closes the panel.</summary>
    public ApikerRequestRow? SelectedRequest
    {
        get => _selectedRequest;
        set
        {
            if (ReferenceEquals(_selectedRequest, value)) return;
            var tab = value is null ? null : OpenRequestTab(value);
            var isSameTab = tab is not null && ReferenceEquals(tab, _panelTab);
            if (!isSameTab) StorePanel();
            var previous = _selectedRequest;
            _selectedRequest = value;
            _panelTab = tab;
            if (tab is null)
            {
                _selectedPreset = null;
                PresetRows.Clear();
            }
            else if (!isSameTab)
            {
                ShowTab(tab);
                PendingPresetLoad = LoadPresetsAsync(tab.Id);
            }
            else if (previous is not null && !previous.HasSameContent(value!))
            {
                RefreshStoredStep(previous);
            }

            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(HasSelectedRequest));
            this.RaisePropertyChanged(nameof(ShowsModuleSettings));
            this.RaisePropertyChanged(nameof(ShowsNothing));
            RaisePanel();
            if (tab is not null) ActiveTab = tab;
        }
    }

    public bool HasSelectedRequest => SelectedRequest is not null;

    private ApikerStepDto? Step => SelectedRequest?.Request.Steps.Count > 0 ? SelectedRequest.Request.Steps[0] : null;

    public string RequestCaption => SelectedRequest is null
        ? ""
        : $"{(SelectedRequest.IsPlayground ? "Playground" : ApikerTreeRow.Flatten(_moduleTree).FirstOrDefault(row => row.Id == SelectedRequest.Request.ModuleId)?.Name ?? SelectedRequest.Request.ModuleId)} · {SelectedRequest.DisplayName}";

    /// <summary>The method being edited; Save writes it with the path.</summary>
    public string RequestMethodDraft
    {
        get => _requestMethodDraft;
        set
        {
            if (value is null || _requestMethodDraft == value) return;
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
            this.RaiseAndSetIfChanged(ref _requestPathDraft, value ?? "");
            this.RaisePropertyChanged(nameof(RequestPathDirty));
        }
    }

    public bool RequestPathDirty => SelectedRequest is not null && !IsRequestLocked
        && (RequestPathDraft.Trim() != SelectedRequest.PathOrUrl || RequestMethodDraft != SelectedRequest.Method);

    public string RequestBodyDraft
    {
        get => _requestBodyDraft;
        set
        {
            if (_requestBodyDraft == value) return;
            this.RaiseAndSetIfChanged(ref _requestBodyDraft, value ?? "");
            this.RaisePropertyChanged(nameof(ShowsRawBody));
            this.RaisePropertyChanged(nameof(CanBeautify));
            SchedulePresetAutosave();
        }
    }

    public ApikerBodyChoice? BodyChoice
    {
        get => BodyChoices.FirstOrDefault(choice => choice.Value == _bodyTypeText);
        set
        {
            if (value is null || value.Value == _bodyTypeText) return;
            _bodyTypeText = value.Value;
            if (IsFormBody && FormRows.Count == 0) AddFormRow(new ApikerFormRow());
            OnPanelEdited();
        }
    }

    public bool IsBodyWrapped
    {
        get => _isBodyWrapped;
        set
        {
            this.RaiseAndSetIfChanged(ref _isBodyWrapped, value);
        }
    }

    public bool ShowsBody => Step is { } step && (MethodsWithBody.Contains(SelectedRequest!.Method) || !string.IsNullOrEmpty(step.Body));

    public bool IsFormBody => _bodyTypeText is "urlencoded" or "multipart";

    public bool AllowsFiles => _bodyTypeText == "multipart";

    /// <summary>A form without rows keeps the raw body in sight, since that text is what gets sent.</summary>
    public bool ShowsRawBody => !IsFormBody || (FormRows.Count == 0 && RequestBodyDraft.Length > 0);

    public bool CanBeautify => ApikerJson.Beautify(RequestBodyDraft) is not null;

    public bool HasPathRows => PathRows.Count > 0;

    public bool AreAllQueryOn
    {
        get => QueryRows.Count > 0 && QueryRows.All(row => row.IsEnabled);
        set
        {
            foreach (var row in QueryRows) row.IsEnabled = value;
        }
    }

    public ApikerEnvironmentChoice? SelectedEnvironment
    {
        get => EnvironmentChoices.Skip(1).FirstOrDefault(choice => string.Equals(choice.Name, _panelTab?.EnvironmentName, StringComparison.OrdinalIgnoreCase))
            ?? EnvironmentChoices.FirstOrDefault();
        set
        {
            if (value is null || _panelTab is null || value == SelectedEnvironment) return;
            _panelTab.EnvironmentName = value == EnvironmentChoices.FirstOrDefault() ? null : value.Name;
            RaisePanel();
        }
    }

    /// <summary>The environment a run uses; null when there is none.</summary>
    private ApikerEnvironmentChoice? RunEnvironment => SelectedEnvironment is { Name.Length: > 0 } choice ? choice : null;

    public string ActiveBaseUrl => RunEnvironment?.BaseUrl ?? "";

    public string BaseText => $"Base: {(ActiveBaseUrl.Trim().Length == 0 ? "(no base URL)" : ActiveBaseUrl)}";

    /// <summary>The complete URL the run sends, shown where the path cannot be edited.</summary>
    public string SendUrl
    {
        get
        {
            var url = ApikerTemplate.PreviewUrl(Step?.PathOrUrl, CaptureInputs());
            return ApikerTemplate.IsAbsolute(url) || RunEnvironment is null ? url : $"{ActiveBaseUrl.TrimEnd('/')}/{url.TrimStart('/')}";
        }
    }

    public bool IsBaseMissing => Step is { } step && !ApikerTemplate.IsAbsolute(step.PathOrUrl) && RunEnvironment is null;

    /// <summary>A tracked request with values of its own, which a reimport can overwrite.</summary>
    public bool HasLocalEdits => IsRequestLocked && CaptureInputs().ToJson() != ApikerPanelInputs.FromStep(Step).ToJson();

    public string MissingText
    {
        get
        {
            var missing = PathRows.Where(row => string.IsNullOrWhiteSpace(row.Value)).Select(row => row.Name).ToList();
            return missing.Count == 0 || IsBaseMissing ? "" : $"Fill {string.Join(", ", missing)} to send.";
        }
    }

    public bool HasMissing => MissingText.Length > 0;

    public bool IsSending => _panelTab?.IsSending == true;

    public bool CanSend => Step is not null && !IsSending && !IsBaseMissing && PathRows.All(row => !string.IsNullOrWhiteSpace(row.Value));

    public string SendText => IsSending ? "Sending" : "Send";

    public void AddQueryParam()
    {
        AddQueryRow(new ApikerQueryRow("", ""));
        OnPanelEdited();
    }

    public void RemoveQueryParam(ApikerQueryRow row)
    {
        row.PropertyChanged -= OnRowChanged;
        QueryRows.Remove(row);
        OnPanelEdited();
    }

    public void AddFormField()
    {
        AddFormRow(new ApikerFormRow());
        OnPanelEdited();
    }

    public void RemoveFormField(ApikerFormRow row)
    {
        row.PropertyChanged -= OnRowChanged;
        FormRows.Remove(row);
        OnPanelEdited();
    }

    public void Beautify()
    {
        if (ApikerJson.Beautify(RequestBodyDraft) is { } pretty) RequestBodyDraft = pretty;
    }

    public void DetachSelected()
    {
        if (SelectedRequest is { } request) AskDetach(request);
    }

    public void RevertSelected()
    {
        if (SelectedRequest is { } request) AskRevert(request);
    }

    public void DuplicateSelected()
    {
        if (SelectedRequest is { } request) Duplicate(request);
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ApikerQueryRow.TypeText) or nameof(ApikerQueryRow.TypeColor)) return;
        OnPanelEdited();
    }

    private void OnPanelEdited()
    {
        RaisePanel();
        SchedulePresetAutosave();
    }

    private void RaisePanel()
    {
        foreach (var name in new[]
        {
            nameof(RequestCaption), nameof(RequestPathDirty), nameof(IsRequestLocked), nameof(BodyChoice), nameof(ShowsBody),
            nameof(IsFormBody), nameof(AllowsFiles), nameof(ShowsRawBody), nameof(CanBeautify), nameof(HasPathRows),
            nameof(AreAllQueryOn), nameof(SelectedEnvironment), nameof(SendUrl), nameof(HasLocalEdits), nameof(ActiveBaseUrl), nameof(BaseText),
            nameof(IsBaseMissing), nameof(MissingText), nameof(HasMissing), nameof(IsSending), nameof(CanSend), nameof(SendText),
            nameof(HasSelectedPreset), nameof(IsRequestInputsShown), nameof(HasPresetConflict), nameof(HasPresetSaveFailure), nameof(PresetStatusText)
        })
        {
            this.RaisePropertyChanged(name);
        }
    }

    private void AddQueryRow(ApikerQueryRow row)
    {
        row.PropertyChanged += OnRowChanged;
        QueryRows.Add(row);
    }

    private void AddFormRow(ApikerFormRow row)
    {
        row.PropertyChanged += OnRowChanged;
        FormRows.Add(row);
    }

    private ApikerPanelInputs CaptureInputs()
    {
        var path = new Dictionary<string, string>(_hiddenPathValues);
        foreach (var row in PathRows.Where(row => row.Value.Length > 0)) path[row.Name] = row.Value;
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        var off = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in QueryRows.Where(row => row.Key.Length > 0))
        {
            if (row.IsExtra || row.Value.Length > 0) query[row.Key] = row.Value;
            if (row.Description.Length > 0) descriptions[row.Key] = row.Description;
            if (!row.IsEnabled) off.Add(row.Key);
        }

        return new ApikerPanelInputs
        {
            Path = path,
            Query = query,
            Off = off,
            Descriptions = descriptions,
            Body = RequestBodyDraft,
            BodyType = _bodyTypeText,
            FormFields = FormRows.Select(row => row.ToInput()).ToList()
        };
    }

    /// <summary>Fills the card from inputs on the stored path, without autosaving the fill itself.</summary>
    private void ApplyInputs(ApikerPanelInputs inputs)
    {
        var wasSuppressed = _suppressPresetAutosave;
        _suppressPresetAutosave = true;
        try
        {
            var template = Step?.PathOrUrl;
            var names = ApikerTemplate.PathParameters(template);
            _hiddenPathValues = inputs.Path.Where(pair => !names.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (var row in PathRows) row.PropertyChanged -= OnRowChanged;
            PathRows.Clear();
            foreach (var name in names)
            {
                var row = new ApikerPathRow(name, inputs.Path.GetValueOrDefault(name, ""));
                row.PropertyChanged += OnRowChanged;
                PathRows.Add(row);
            }

            foreach (var row in QueryRows) row.PropertyChanged -= OnRowChanged;
            QueryRows.Clear();
            var parameters = ApikerTemplate.QueryParameters(template);
            foreach (var parameter in parameters)
            {
                AddQueryRow(ApikerQueryRow.ForPlaceholder(parameter, inputs.Query.GetValueOrDefault(parameter.Key, "")));
            }

            foreach (var pair in inputs.Query.Where(pair => parameters.All(parameter => parameter.Key != pair.Key)))
            {
                AddQueryRow(new ApikerQueryRow(pair.Key, pair.Value));
            }

            foreach (var row in QueryRows)
            {
                row.IsEnabled = !inputs.Off.Contains(row.Key);
                row.Description = inputs.Descriptions.GetValueOrDefault(row.Key, "");
            }

            foreach (var row in FormRows) row.PropertyChanged -= OnRowChanged;
            FormRows.Clear();
            foreach (var field in inputs.FormFields) AddFormRow(new ApikerFormRow(field));
            _bodyTypeText = inputs.BodyType;
            RequestBodyDraft = inputs.Body;
        }
        finally
        {
            _suppressPresetAutosave = wasSuppressed;
        }

        RaisePanel();
    }

    /// <summary>Puts what the card shows into its tab.</summary>
    private void StorePanel()
    {
        if (_panelTab is not { } tab) return;
        tab.Inputs = CaptureInputs();
        tab.Preset = _selectedPreset;
        tab.StoredBody = Step?.Body ?? "";
        var isDirty = RequestPathDirty;
        tab.MethodDraft = isDirty ? RequestMethodDraft : null;
        tab.PathDraft = isDirty ? RequestPathDraft : null;
    }

    private void ShowTab(ApikerTab tab)
    {
        var step = Step;
        RequestMethodDraft = tab.MethodDraft ?? SelectedRequest!.Method;
        RequestPathDraft = tab.PathDraft ?? step?.PathOrUrl ?? "";
        var inputs = tab.Inputs ?? ApikerPanelInputs.FromStep(step);
        // A body nobody typed follows the stored one.
        if (tab.Preset is null && tab.Inputs is not null && inputs.Body == tab.StoredBody) inputs = inputs with { Body = step?.Body ?? "" };
        _selectedPreset = null;
        PresetRows.Clear();
        ApplyInputs(inputs);
        if (tab.Preset is { } preset)
        {
            PresetRows.Add(preset);
            _selectedPreset = preset;
            preset.IsSelected = true;
        }

        RefreshEnvironments();
    }

    /// <summary>The same request read again: what is typed stays, on top of the new stored step.</summary>
    private void RefreshStoredStep(ApikerRequestRow previous)
    {
        var inputs = CaptureInputs();
        if (_selectedPreset is null && inputs.Body == (previous.Body ?? "")) inputs = inputs with { Body = Step?.Body ?? "" };
        var isUnedited = RequestPathDraft.Trim() == previous.PathOrUrl && RequestMethodDraft == previous.Method;
        if (isUnedited)
        {
            RequestMethodDraft = SelectedRequest!.Method;
            RequestPathDraft = SelectedRequest.PathOrUrl;
        }

        ApplyInputs(inputs);
    }

    /// <summary>Drops what was typed for a request, such as after a revert.</summary>
    private void ResetTabInputs(string requestId)
    {
        if (Tabs.FirstOrDefault(tab => tab.IsRequest && tab.Id == requestId) is not { } tab) return;
        tab.Inputs = null;
        tab.OwnInputs = null;
        tab.Preset = null;
        tab.MethodDraft = null;
        tab.PathDraft = null;
        if (!ReferenceEquals(tab, _panelTab)) return;
        SelectedPreset = null;
        ResetPathDrafts();
        ApplyInputs(ApikerPanelInputs.FromStep(Step));
    }

    private void ResetPathDrafts()
    {
        RequestMethodDraft = SelectedRequest?.Method ?? "GET";
        RequestPathDraft = SelectedRequest?.PathOrUrl ?? "";
    }

    /// <summary>The module followed by its ancestors, nearest first.</summary>
    private List<ApikerModuleDetailDto> ModuleChain(string moduleId)
    {
        var parents = ApikerTreeRow.Flatten(_moduleTree).ToDictionary(row => row.Id, row => row.Node!.ParentId);
        var chain = new List<ApikerModuleDetailDto>();
        var seenSet = new HashSet<string>(StringComparer.Ordinal);
        for (string? id = moduleId; !string.IsNullOrEmpty(id) && seenSet.Add(id); id = parents.GetValueOrDefault(id))
        {
            if (_moduleDetails.GetValueOrDefault(id) is { } detail) chain.Add(detail);
        }

        return chain;
    }

    /// <summary>The default first (the nearest one marked so), then every name the module can run with.</summary>
    private void RefreshEnvironments()
    {
        var choices = new List<ApikerEnvironmentChoice>();
        ApikerEnvironmentChoice? fallback = null;
        if (SelectedRequest is { IsPlayground: false } request)
        {
            var chain = ModuleChain(request.Request.ModuleId);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var detail in chain)
            {
                foreach (var environment in detail.Environments)
                {
                    if (!names.Add(environment.Name)) continue;
                    var label = detail.Module.Id == request.Request.ModuleId ? environment.Name : $"{environment.Name} ({detail.Module.Name})";
                    choices.Add(new ApikerEnvironmentChoice(environment.Name, environment.BaseUrl, label));
                }
            }

            var name = chain.SelectMany(detail => detail.Environments).FirstOrDefault(environment => environment.IsDefault)?.Name;
            fallback = choices.FirstOrDefault(choice => string.Equals(choice.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        choices.Insert(0, fallback is null
            ? new ApikerEnvironmentChoice("", "", "No environment")
            : fallback with { Label = $"Default ({fallback.Name})" });

        if (!choices.SequenceEqual(EnvironmentChoices))
        {
            EnvironmentChoices.Clear();
            foreach (var choice in choices) EnvironmentChoices.Add(choice);
        }

        RaisePanel();
    }

    private async Task SaveRequestPathAsync()
    {
        if (SelectedRequest is not { } request || !RequestPathDirty) return;
        var path = RequestPathDraft.Trim();
        if (path.Length == 0)
        {
            SetStatus("The path is required.", true);
            return;
        }

        Busy = true;
        try
        {
            var updated = await _apiClient.UpdateApikerRequestPathAsync(request.Id, path, RequestMethodDraft, request.IsPlayground);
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

        await LoadAsync();
    }

    /// <summary>Sends the active tab's request. The result goes to that tab, also when another one is shown by then.</summary>
    private async Task SendRequestAsync()
    {
        if (SelectedRequest is not { } request || _panelTab is not { } tab || !CanSend) return;
        var inputs = CaptureInputs();
        var query = new Dictionary<string, string>(StringComparer.Ordinal);
        // One value per name: the last row wins, like the URL the user sees.
        foreach (var row in QueryRows.Where(row => row.IsEnabled && row.Key.Length > 0 && row.Value.Length > 0)) query[row.Key] = row.Value;
        var body = !ShowsBody || (inputs.Body.Length == 0 && string.IsNullOrEmpty(Step?.Body)) ? null : inputs.Body;
        var payload = new ApikerRunPayload(
            request.Id,
            body,
            query,
            PathRows.ToDictionary(row => row.Name, row => row.Value),
            inputs.BodyType,
            inputs.FormFields,
            RunEnvironment?.Name);

        tab.IsSending = true;
        tab.Response = null;
        RaisePanel();
        try
        {
            // A preview that fails must not stop the run.
            var curl = (await _apiClient.GetApikerCurlAsync(payload)).Value?.Curl ?? "";
            var result = await _apiClient.RunApikerRequestAsync(payload);
            tab.Response = new ApikerResponse(result, curl, DecodeBase64(result?.BodyBase64));
        }
        finally
        {
            tab.IsSending = false;
            RaisePanel();
        }
    }

    /// <summary>A failure of something only the view can do, such as the clipboard.</summary>
    public void ReportViewFailure(Exception error, string message)
    {
        _logger.LogWarning(error, "{Failure}", message);
        SetStatus(message, true);
    }

    /// <summary>Writes the binary body's exact bytes to the file the view's dialog returned.</summary>
    public async Task<bool> SaveResponseToFileAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return false;
        if (ActiveTab?.Response?.Bytes is not { Length: > 0 } bytes)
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
}
