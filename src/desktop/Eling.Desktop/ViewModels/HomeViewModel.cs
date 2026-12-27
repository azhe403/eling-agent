using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The home page: the statistics of the dashboard's home. Every read fails on its own, so
/// one broken route leaves the other cards filled.
/// </summary>
public sealed class HomeViewModel : ViewModelBase
{
    private const int FeedLimit = 8;
    private const int ShownWorkspaces = 6;
    private const string Good = "#22c55e";
    private const string Warn = "#f59e0b";
    private const string Bad = "#ef4444";
    private const string Muted = "#525252";

    private readonly ElingApiClient _api;
    private readonly TimeSpan _reloadDelay;
    private bool _isLoading;
    private bool _isLoaded;
    private bool _isReloadWanted;
    private bool _isShown;
    private Task? _scheduledTask;
    private string _streamStatus = "connecting";
    private HomeRow _streamRow = new(Warn, "Live stream", "", "reconnecting");
    private IReadOnlyList<HomeVital> _vitalList = [];
    private IReadOnlyList<HomeRow> _memoryRowList = [];
    private IReadOnlyList<HomeRow> _activityRowList = [];
    private IReadOnlyList<HomeRow> _workspaceRowList = [];
    private IReadOnlyList<HomeRow> _platformRowList = [];
    private string _memoryEmptyText = "";
    private string _activityEmptyText = "";
    private string _workspaceEmptyText = "";

    public HomeViewModel(ElingApiClient api, TimeSpan? reloadDelay = null)
    {
        _api = api;
        _reloadDelay = reloadDelay ?? TimeSpan.FromMilliseconds(350);
    }

    public bool IsLoading { get => _isLoading; private set => this.RaiseAndSetIfChanged(ref _isLoading, value); }
    public bool IsLoaded { get => _isLoaded; private set => this.RaiseAndSetIfChanged(ref _isLoaded, value); }
    public IReadOnlyList<HomeVital> Vitals { get => _vitalList; private set => this.RaiseAndSetIfChanged(ref _vitalList, value); }
    public IReadOnlyList<HomeRow> Memories { get => _memoryRowList; private set => this.RaiseAndSetIfChanged(ref _memoryRowList, value); }
    public IReadOnlyList<HomeRow> Activity { get => _activityRowList; private set => this.RaiseAndSetIfChanged(ref _activityRowList, value); }
    public IReadOnlyList<HomeRow> Workspaces { get => _workspaceRowList; private set => this.RaiseAndSetIfChanged(ref _workspaceRowList, value); }
    public IReadOnlyList<HomeRow> Platform { get => _platformRowList; private set => this.RaiseAndSetIfChanged(ref _platformRowList, value); }
    public HomeRow Stream { get => _streamRow; private set => this.RaiseAndSetIfChanged(ref _streamRow, value); }

    /// <summary>Why a list shows nothing; empty when it has rows.</summary>
    public string MemoriesEmptyText { get => _memoryEmptyText; private set => this.RaiseAndSetIfChanged(ref _memoryEmptyText, value); }
    public string ActivityEmptyText { get => _activityEmptyText; private set => this.RaiseAndSetIfChanged(ref _activityEmptyText, value); }
    public string WorkspacesEmptyText { get => _workspaceEmptyText; private set => this.RaiseAndSetIfChanged(ref _workspaceEmptyText, value); }

    /// <summary>The user asks for another page, named as the main window names its sections.</summary>
    public event Action<string>? PageRequested;

    public void OpenPage(string section) => PageRequested?.Invoke(section);

    /// <summary>A hidden page does not follow the live events.</summary>
    public void SetShown(bool isShown) => _isShown = isShown;

    /// <summary>The state of the instance's event stream. A reconnect reads the page again.</summary>
    public void SetStreamStatus(string status)
    {
        var isReconnect = status == "connected" && _streamStatus != "connected";
        _streamStatus = status;
        Stream = status switch
        {
            "connected" => new HomeRow(Good, "Live stream", "", "connected"),
            "connecting" => new HomeRow(Warn, "Live stream", "", "reconnecting"),
            _ => new HomeRow(Bad, "Live stream", "", "disconnected")
        };
        if (Platform.Count > 1) Platform = [Platform[0], Stream, .. Platform.Skip(2)];
        if (isReconnect) _ = ScheduleReloadAsync();
    }

    /// <summary>Events come in bursts: one read follows them shortly after.</summary>
    public Task ScheduleReloadAsync()
    {
        if (!_isShown) return Task.CompletedTask;
        if (_scheduledTask is not { IsCompleted: false }) _scheduledTask = ReloadLaterAsync();
        return _scheduledTask;
    }

    public async Task LoadAsync()
    {
        if (IsLoading)
        {
            _isReloadWanted = true;
            return;
        }

        IsLoading = true;
        do
        {
            _isReloadWanted = false;
            await ReadAsync();
        }
        while (_isReloadWanted);

        IsLoading = false;
        IsLoaded = true;
    }

    private async Task ReloadLaterAsync()
    {
        await Task.Delay(_reloadDelay);
        await LoadAsync();
    }

    private async Task ReadAsync()
    {
        var statsTask = _api.GetHomeAsync<MemoryStatsDto>("api/stats/memories");
        var memoriesTask = _api.GetHomeAsync<MemoryListDto>($"api/aggregated/memories?limit={FeedLimit}");
        var changesTask = _api.GetRecentChangesAsync(FeedLimit);
        var runtimesTask = _api.GetHomeAsync<List<CoordinatorRuntimeDto>>("api/coordinator/runtimes?includeRegistered=true&allProcesses=true");
        var statusesTask = _api.GetHomeAsync<List<ProjectCodebaseStatusDto>>("api/coordinator/projects/codebase-statuses");
        var connectionsTask = _api.GetHomeAsync<List<DatabaseConnectionDto>>("api/databases");
        var healthTask = _api.GetHomeAsync<BackendHealthDto>("api/health");
        var toolsTask = _api.GetHomeAsync<List<ToolItemDto>>("api/tools");
        var judgeTask = _api.GetHomeAsync<JudgeConfigDto>("api/judge/config");
        await Task.WhenAll(statsTask, memoriesTask, changesTask, runtimesTask, statusesTask, connectionsTask, healthTask, toolsTask, judgeTask);

        var runtimes = await runtimesTask;
        var workspaces = runtimes.Value is null
            ? null
            : WorkspaceAggregator.Aggregate(runtimes.Value, (await statusesTask).Value ?? [], null).Workspaces
                .OrderByDescending(workspace => workspace.IsRunning)
                .ThenBy(workspace => workspace.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        ShowVitals(await statsTask, workspaces, Problem(runtimes), await connectionsTask);
        ShowMemories(await memoriesTask);
        ShowActivity(await changesTask);
        ShowWorkspaces(workspaces, Problem(runtimes));
        Platform = [Backend(await healthTask), Stream, Judge(await judgeTask), Tools(await toolsTask)];
    }

    private void ShowVitals(
        ApiResult<MemoryStatsDto> stats,
        List<WorkspaceItemDto>? workspaces,
        string workspaceProblem,
        ApiResult<List<DatabaseConnectionDto>> connections)
    {
        var total = stats.Value?.Total;
        var types = (stats.Value?.ByType ?? [])
            .Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value)
            .Take(3)
            .Select(pair => $"{pair.Value} {pair.Key.ToLowerInvariant()}");
        var list = workspaces ?? [];
        var running = list.Count(workspace => workspace.IsRunning);
        var files = list.Sum(workspace => workspace.Files);
        var newest = list.Select(workspace => ParseTime(workspace.LastIndexedAt)).Max();
        var live = list.Where(workspace => workspace.ProcessCount > 0).ToList();
        var processes = live.Sum(workspace => workspace.ProcessCount);
        var resources = processes == 0
            ? "no live processes"
            : $"across {Count(processes, "live process", "es")} · {Count(live.Count, "workspace", "s")}";
        var readOnly = connections.Value?.Count(connection => connection.ReadOnly) ?? 0;

        Vitals =
        [
            new("Memories", total?.ToString(CultureInfo.CurrentCulture) ?? "—",
                stats.Value is null ? Problem(stats) : total == 0 ? "Nothing saved yet" : string.Join(" · ", types), "memories", "BrainIcon"),
            new("Workspaces", workspaces is null ? "—" : running.ToString(CultureInfo.CurrentCulture),
                workspaces is null ? workspaceProblem : list.Count == running ? "all running" : $"{running} running · {list.Count - running} offline", "workspaces", "FolderGitIcon"),
            new("Indexed", workspaces is null ? "—" : files.ToString("N0", CultureInfo.CurrentCulture),
                workspaces is null ? workspaceProblem
                : files == 0 ? "No index built yet"
                : $"{list.Sum(workspace => workspace.Chunks):N0} chunks · {(newest is { } at ? $"indexed {Ago(at)}" : "never indexed")}", "codebase", "BookOpenIcon"),
            new("Connections", connections.Value?.Count.ToString(CultureInfo.CurrentCulture) ?? "—",
                connections.Value is not { } found ? Problem(connections)
                : found.Count == 0 ? "None registered"
                : readOnly > 0 ? $"{readOnly} read only" : "all writable", "databases", "DatabaseIcon"),
            new("CPU", processes == 0 ? "—" : $"{Math.Round(live.Sum(workspace => workspace.TotalCpuPercent ?? 0), 1)}%",
                workspaces is null ? workspaceProblem : resources, "workspaces", "CpuIcon"),
            new("Memory", processes == 0 ? "—" : Bytes(live.Sum(workspace => workspace.TotalMemoryBytes ?? 0)),
                workspaces is null ? workspaceProblem : resources, "workspaces", "MemoryStickIcon")
        ];
    }

    private void ShowMemories(ApiResult<MemoryListDto> result)
    {
        Memories = (result.Value?.Items ?? []).Select(memory => new HomeRow(
            memory.IsGlobalScope ? "#3b82f6" : memory.IsLocalScope ? "#8b5cf6" : Muted,
            memory.Content,
            string.Join(" · ", new[]
            {
                memory.Type,
                memory.IsGlobalScope ? "global" : memory.Project?.Id ?? "Workspace",
                memory.IsLocalScope ? "project-local" : "",
                memory.IsNotActive ? memory.Status : ""
            }.Where(part => part.Length > 0)),
            Ago(memory.UpdatedAt))).ToList();
        MemoriesEmptyText = result.Value is null ? Problem(result)
            : Memories.Count == 0 ? "No memories yet\nAnything an agent saves shows up here as it arrives." : "";
    }

    private void ShowActivity(ApiResult<AuditEventListDto> result)
    {
        Activity = (result.Value?.Items ?? []).Select(change => new HomeRow(
            change.Outcome switch { "success" => Good, "error" => Bad, "denied" => Warn, _ => Muted },
            change.Action,
            $"{change.Actor}{(string.IsNullOrEmpty(change.Scope) ? "" : $" · {change.Scope}")}",
            Ago(change.Timestamp))).ToList();
        ActivityEmptyText = result.Value is null ? Problem(result)
            : Activity.Count == 0 ? "No changes in the last 24 hours\nSaves, updates and deletions are recorded here as they happen." : "";
    }

    private void ShowWorkspaces(List<WorkspaceItemDto>? workspaces, string problem)
    {
        Workspaces = (workspaces ?? []).Take(ShownWorkspaces).Select(workspace => new HomeRow(
            workspace.IsRunning ? Good : Muted,
            workspace.Name,
            string.Join(" · ", new[]
            {
                workspace.ProcessCount == 1 ? "1 process" : $"{workspace.ProcessCount} processes",
                workspace.Files == 0 ? "not indexed" : $"{workspace.Files:N0} files · {workspace.Chunks:N0} chunks",
                ParseTime(workspace.LastIndexedAt) is { } at ? $"indexed {Ago(at)}" : ""
            }.Where(part => part.Length > 0)),
            string.Join(" · ", new[]
            {
                workspace.TotalCpuPercent is { } cpu ? $"{Math.Round(cpu, 1)}%" : "",
                workspace.TotalMemoryBytes is { } bytes ? Bytes(bytes) : ""
            }.Where(part => part.Length > 0)))).ToList();
        WorkspacesEmptyText = workspaces is null ? problem
            : Workspaces.Count == 0 ? "No workspaces yet\nA workspace appears once an agent session runs in a folder." : "";
    }

    private static HomeRow Backend(ApiResult<BackendHealthDto> result) => result.Value is { } health
        ? new HomeRow(Good, "Backend", "", $"healthy · pid {health.Pid}")
        : new HomeRow(Bad, "Backend", "", Problem(result));

    private static HomeRow Judge(ApiResult<JudgeConfigDto> result)
    {
        if (result.Value is not { } judge) return new HomeRow(Bad, "Semantic judge", "", "unknown");
        if (!judge.Enabled) return new HomeRow(Warn, "Semantic judge", "", "off");
        if (!judge.IsConfigured) return new HomeRow(Warn, "Semantic judge", "", "on · no provider");
        return new HomeRow(Good, "Semantic judge", "", string.IsNullOrEmpty(judge.Model) ? "on" : $"on · {judge.Model}");
    }

    private static HomeRow Tools(ApiResult<List<ToolItemDto>> result)
    {
        if (result.Value is not { } tools) return new HomeRow(Bad, "MCP tools", "", Problem(result));
        var disabled = tools.Count(tool => !tool.Enabled);
        var text = $"{tools.Count - disabled} enabled{(disabled > 0 ? $" · {disabled} disabled" : "")}";
        return new HomeRow(disabled > 0 ? Warn : Good, "MCP tools", "", text);
    }

    private static string Problem<T>(ApiResult<T> result) => result.Failure switch
    {
        ApiFailure.None => "",
        ApiFailure.Unsupported or ApiFailure.NotFound => "Eling on this instance is too old for this.",
        _ => result.Error
    };

    private static string Count(int count, string word, string plural) => $"{count} {word}{(count == 1 ? "" : plural)}";

    private static string Bytes(long bytes) => bytes >= 1L << 30
        ? $"{bytes / (double)(1L << 30):0.0} GB"
        : $"{bytes / (double)(1L << 20):0.0} MB";

    private static DateTimeOffset? ParseTime(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;

    private static string Ago(DateTimeOffset at)
    {
        var age = DateTimeOffset.UtcNow - at;
        if (age.TotalSeconds < 60) return "just now";
        return age.TotalDays < 7 ? LeaseText.Ago(age.TotalSeconds) : at.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
    }
}
