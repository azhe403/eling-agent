using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Desktop.Formatting;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The Redis key browser of the Databases page: database selector, key tree, value
/// inspector, command runner and deletes. The dashboard's browser is the reference.
/// </summary>
public sealed partial class RedisViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;
    private readonly ILogger _logger;
    private readonly Dictionary<string, RedisPageDto> _pageDictionary = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedSet = new(StringComparer.Ordinal);
    private DatabaseConnectionDto? _connectionDto;
    private RedisDatabaseOption? _databaseOption;
    private int _database;
    private int _treeGeneration;
    private int _loadingCount;
    private string _prefixText = "";
    private string _rootPrefix = "";

    public RedisViewModel(ElingApiClient apiClient, ILogger logger)
    {
        _apiClient = apiClient;
        _logger = logger;
    }

    public ObservableCollection<RedisDatabaseOption> Databases { get; } = [];

    public ObservableCollection<RedisTreeRow> Rows { get; } = [];

    public ControlMessage Message { get; } = new();

    /// <summary>The clock of the countdowns; tests set it.</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public bool IsOpen => _connectionDto is not null;

    public string Title => $"Redis \u00b7 {_connectionDto?.Name} \u00b7 db{_database}";

    public string Subtitle => $"Browse keys for logical database {_database}. Click a key to inspect its value.";

    public int Database => _database;

    public RedisDatabaseOption? SelectedDatabaseOption
    {
        get => _databaseOption;
        set
        {
            // The list being rebuilt clears the selection; that is not a choice.
            if (value is null) return;
            this.RaiseAndSetIfChanged(ref _databaseOption, value);
            if (value.Index != _database) _ = SwitchDatabaseAsync(value.Index);
        }
    }

    public string PrefixText
    {
        get => _prefixText;
        set => this.RaiseAndSetIfChanged(ref _prefixText, value ?? "");
    }

    public bool IsLoading => _loadingCount > 0;

    public bool HasTree => _pageDictionary.ContainsKey(_rootPrefix);

    public bool HasNoTree => !HasTree;

    public string EmptyText => IsLoading ? "Loading\u2026"
        : _rootPrefix.Length == 0 ? "Press Root to load the key tree."
        : $"Nothing loaded under {_rootPrefix} \u2014 press Browse.";

    public bool CanLoadMore => _pageDictionary.TryGetValue(_rootPrefix, out var page) && !page.Complete;

    public string CountsText
    {
        get
        {
            if (!_pageDictionary.TryGetValue(_rootPrefix, out var root)) return "No Redis key tree loaded yet.";
            var pages = _pageDictionary.Values.Where(page => page.Prefix.StartsWith(_rootPrefix, StringComparison.Ordinal)).ToList();
            var label = $"{pages.Sum(page => page.Nodes.Count)} prefixes \u00b7 {pages.Sum(page => page.Keys.Count)} keys";
            label += _rootPrefix.Length == 0 ? " (this level)" : $" under {_rootPrefix}";
            label += $"{(root.Complete ? "" : " (more)")} \u00b7 scanned {root.Scanned} so far";
            var cached = RedisText.CachedAsOf(root.FromCache, root.CachedAt);
            return cached.Length == 0 ? label : $"{label} \u00b7 {cached}";
        }
    }

    /// <summary>Shows a connection, or forgets it with null. The same connection again keeps everything.</summary>
    public async Task OpenAsync(DatabaseConnectionDto? connection)
    {
        if (connection?.Id == _connectionDto?.Id)
        {
            _connectionDto = connection;
            return;
        }

        _connectionDto = connection;
        _database = 0;
        _databaseOption = null;
        Databases.Clear();
        ResetDatabaseState();
        CommandText = "";
        this.RaisePropertyChanged(nameof(IsOpen));
        RaiseTarget();
        if (connection is null) return;

        var generation = _treeGeneration;
        SetLoading(1);
        var first = await LoadDatabasesAsync(refresh: false);
        SetLoading(-1);
        if (generation != _treeGeneration) return;
        if (first is { } index) _database = index;
        ShowDatabaseOption();
        RaiseTarget();
        await LoadPageAsync(_rootPrefix, refresh: false);
    }

    public async Task SwitchDatabaseAsync(int database)
    {
        _database = database;
        ResetDatabaseState();
        ShowDatabaseOption();
        RaiseTarget();
        await LoadPageAsync("", refresh: false);
    }

    public Task BrowseAsync()
    {
        _rootPrefix = PrefixText.Trim();
        ResetTree();
        return LoadPageAsync(_rootPrefix, refresh: true);
    }

    public async Task RootAsync()
    {
        PrefixText = "";
        _rootPrefix = "";
        ResetTree();
        await LoadDatabasesAsync(refresh: true);
        await LoadPageAsync("", refresh: true);
    }

    public void CollapseAll()
    {
        _expandedSet.Clear();
        ShowRows();
    }

    public async Task ToggleAsync(RedisTreeRow row)
    {
        var prefix = row.Path;
        if (!_expandedSet.Remove(prefix)) _expandedSet.Add(prefix);
        ShowRows();
        if (_expandedSet.Contains(prefix) && !_pageDictionary.ContainsKey(prefix)) await LoadPageAsync(prefix, refresh: false);
    }

    public async Task LoadMoreAsync()
    {
        var prefix = _rootPrefix;
        if (_connectionDto is not { } connection || !_pageDictionary.TryGetValue(prefix, out var page) || page.Complete) return;
        var generation = _treeGeneration;
        SetLoading(1);
        var result = await _apiClient.GetRedisKeysAsync(connection.Id, _database, prefix, page.Cursor, page.PageOffset, refresh: false);
        SetLoading(-1);
        if (generation != _treeGeneration || !_pageDictionary.TryGetValue(prefix, out var current)) return;
        if (!result.IsSuccess || result.Value is not { } next)
        {
            Message.Error(result.Describe("Redis key browse failed"));
            return;
        }

        _pageDictionary[prefix] = next with
        {
            Nodes = [.. current.Nodes.Concat(next.Nodes).DistinctBy(node => node.Prefix)],
            Keys = [.. current.Keys.Concat(next.Keys).DistinctBy(key => key.Key)],
            Scanned = current.Scanned + next.Scanned
        };
        ShowRows();
    }

    private async Task<int?> LoadDatabasesAsync(bool refresh)
    {
        if (_connectionDto is not { } connection) return null;
        var result = await _apiClient.GetRedisDatabasesAsync(connection.Id, refresh);
        if (_connectionDto?.Id != connection.Id) return null;
        if (!result.IsSuccess || result.Value is not { } list)
        {
            Message.Error(result.Describe("Redis databases failed"));
            return null;
        }

        Databases.Clear();
        foreach (var item in list.OrderBy(item => item.Index))
        {
            var cached = RedisText.CachedAsOf(item.FromCache, item.CachedAt);
            Databases.Add(new RedisDatabaseOption(item.Index, $"db{item.Index} \u00b7 {item.Keys} keys{(cached.Length == 0 ? "" : $" \u00b7 {cached}")}"));
        }

        ShowDatabaseOption();
        if (!refresh && list.Any(item => item.FromCache)) _ = LoadDatabasesAsync(refresh: true);
        return list.Count > 0 ? list.Min(item => item.Index) : null;
    }

    /// <summary>Selects the open database, adding it when the server did not list it.</summary>
    private void ShowDatabaseOption()
    {
        var option = Databases.FirstOrDefault(item => item.Index == _database);
        if (option is null)
        {
            option = new RedisDatabaseOption(_database, $"db{_database}");
            Databases.Add(option);
        }

        _databaseOption = option;
        this.RaisePropertyChanged(nameof(SelectedDatabaseOption));
    }

    /// <param name="silent">A background reload: no loading text, and a failure is only logged.</param>
    private async Task LoadPageAsync(string prefix, bool refresh, bool silent = false)
    {
        if (_connectionDto is not { } connection) return;
        var generation = _treeGeneration;
        if (!silent) SetLoading(1);
        var result = await _apiClient.GetRedisKeysAsync(connection.Id, _database, prefix, 0, 0, refresh);
        if (!silent) SetLoading(-1);
        if (generation != _treeGeneration) return;
        if (!result.IsSuccess || result.Value is not { Nodes: not null, Keys: not null } page)
        {
            if (!silent) Message.Error(result.Describe("Redis key browse failed"));
            return;
        }

        _pageDictionary[prefix] = page;
        if (!silent) Message.Clear();
        ShowRows();
        // A cached page is painted at once, then asked again from the server.
        if (!refresh && page.FromCache) await LoadPageAsync(prefix, refresh: true, silent: true);
    }

    private void ResetDatabaseState()
    {
        PrefixText = "";
        _rootPrefix = "";
        ResetTree();
        CloseInspect();
        CancelDelete();
        CommandResult = "";
        Message.Clear();
    }

    private void ResetTree()
    {
        _treeGeneration++;
        _pageDictionary.Clear();
        _expandedSet.Clear();
        ShowRows();
    }

    private void ShowRows()
    {
        Rows.Clear();
        AddRows(_rootPrefix, 0);
        ShowClock();
        this.RaisePropertyChanged(nameof(HasTree));
        this.RaisePropertyChanged(nameof(HasNoTree));
        this.RaisePropertyChanged(nameof(EmptyText));
        this.RaisePropertyChanged(nameof(CanLoadMore));
        this.RaisePropertyChanged(nameof(CountsText));
    }

    private void AddRows(string prefix, int depth)
    {
        if (!_pageDictionary.TryGetValue(prefix, out var page)) return;
        foreach (var node in page.Nodes)
        {
            var expanded = _expandedSet.Contains(node.Prefix);
            Rows.Add(new RedisTreeRow(depth, node.Segment, node.Prefix, isExpanded: expanded));
            if (expanded && node.Prefix != prefix) AddRows(node.Prefix, depth + 1);
        }

        foreach (var key in page.Keys)
        {
            Rows.Add(new RedisTreeRow(depth, key.Key, key.Key, key) { IsSelected = key.Key == _inspectKey });
        }
    }

    private void SetLoading(int change)
    {
        _loadingCount += change;
        this.RaisePropertyChanged(nameof(IsLoading));
        this.RaisePropertyChanged(nameof(EmptyText));
    }

    private void RaiseTarget()
    {
        this.RaisePropertyChanged(nameof(Database));
        this.RaisePropertyChanged(nameof(Title));
        this.RaisePropertyChanged(nameof(Subtitle));
    }
}
