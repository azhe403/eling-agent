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
/// The Tools page: every MCP tool with its policy switch, grouped into cards
/// with a master switch. The dashboard's tools page is the reference; the
/// policy applies immediately without restarting the backend.
/// </summary>
public class ToolsViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly List<ToolRow> _allTools = [];

    private string _query = "";
    private bool _loading;
    private string _statusMessage = "";
    private bool _statusIsError;

    public ToolsViewModel(
        ElingApiClient apiClient,
        ILogger<ToolsViewModel> logger)
    {
        _apiClient = apiClient;
        _logger = logger;

        RefreshCommand = ReactiveCommand.CreateFromTask(LoadAsync);
        ToggleToolCommand = ReactiveCommand.CreateFromTask<ToolRow>(ToggleToolAsync);
        ToggleGroupCommand = ReactiveCommand.CreateFromTask<ToolGroupRow>(ToggleGroupAsync);
    }

    public ObservableCollection<ToolGroupRow> Groups { get; } = [];

    public ReactiveCommand<System.Reactive.Unit, System.Reactive.Unit> RefreshCommand { get; }
    public ReactiveCommand<ToolRow, System.Reactive.Unit> ToggleToolCommand { get; }
    public ReactiveCommand<ToolGroupRow, System.Reactive.Unit> ToggleGroupCommand { get; }

    public bool Loading
    {
        get => _loading;
        private set => this.RaiseAndSetIfChanged(ref _loading, value);
    }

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

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            this.RaiseAndSetIfChanged(ref _query, value);
            RebuildGroups();
        }
    }

    public bool HasGroups => Groups.Count > 0;

    public string EnabledSummary =>
        $"{_allTools.Count(tool => tool.Enabled)} of {_allTools.Count} tools enabled.";

    public async Task LoadAsync()
    {
        Loading = true;
        try
        {
            var tools = await _apiClient.GetToolsAsync();
            if (tools is null)
            {
                SetStatus("Failed to load tools.", true);
                return;
            }

            ApplyTools(tools);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load the tool policy");
            SetStatus($"Failed to load tools: {ex.Message}", true);
        }
        finally
        {
            Loading = false;
        }
    }

    private void ApplyTools(IReadOnlyList<ToolItemDto> tools)
    {
        _allTools.Clear();
        foreach (var tool in tools)
        {
            _allTools.Add(new ToolRow(tool));
        }

        RebuildGroups();
        this.RaisePropertyChanged(nameof(EnabledSummary));
    }

    private void RebuildGroups()
    {
        var query = Query.Trim();
        var matching = query.Length == 0
            ? _allTools
            : _allTools.Where(tool => tool.Matches(query)).ToList();

        Groups.Clear();
        foreach (var group in ToolGroupCatalog.Order(matching.Select(tool => tool.Group).Distinct()))
        {
            var members = matching.Where(tool => tool.Group == group).ToList();
            if (members.Count == 0) continue;
            Groups.Add(new ToolGroupRow(group, members));
        }

        this.RaisePropertyChanged(nameof(HasGroups));
    }

    private void SetStatus(string message, bool isError)
    {
        StatusIsError = isError;
        StatusMessage = message;
    }

    private async Task ToggleToolAsync(ToolRow? tool)
    {
        if (tool is null || tool.IsProtected) return;

        var target = !tool.Enabled;
        var updated = await _apiClient.UpdateToolPolicyAsync(tool.Name, null, target);
        if (updated is null)
        {
            SetStatus($"Failed to update {tool.Name}.", true);
            return;
        }

        ApplyTools(updated);
        SetStatus($"{tool.Name} {(target ? "enabled" : "disabled")}.", false);
    }

    private async Task ToggleGroupAsync(ToolGroupRow? group)
    {
        if (group is null || !group.HasToggleable) return;

        // All on (or mixed) turns the group on; only a fully-on group turns off.
        var target = group.MasterCheckState != true;
        var updated = await _apiClient.UpdateToolPolicyAsync(null, group.Key, target);
        if (updated is null)
        {
            SetStatus($"Failed to update the {group.Key} group.", true);
            return;
        }

        ApplyTools(updated);
        SetStatus($"{group.Title} {(target ? "enabled" : "disabled")}.", false);
    }
}
