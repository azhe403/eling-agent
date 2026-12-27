using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Eling.Core.Database;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Microsoft.Extensions.Logging;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The data card of a table: the grid, the filter builder and the row changes.
/// A change is written through the mutate endpoint, and a delete asks first.
/// </summary>
public class TableDataViewModel : ViewModelBase
{
    private const double ColumnWidth = 190;
    private const double KeyWidth = 70;

    private readonly ElingApiClient _apiClient;
    private readonly ILogger _logger;
    private readonly Func<bool, Task> _browseAction;

    private readonly Dictionary<string, string> _columnTypes = [];
    private ExplorerTab? _currentTab;
    private DatabaseConnectionDto? _tableConnection;
    private TableSchema? _tableSchema;
    private GridRow? _deletingRow;
    private bool _isReadOnlyNotice;
    private bool _isFilterOpen;
    private bool _isAdding;
    private bool _isFromCache;
    private bool _isMutating;
    private string _cacheText = "";
    private string _errorText = "";
    private string _footerText = "Total rows: -";

    public TableDataViewModel(ElingApiClient apiClient, ILogger logger, Func<bool, Task> browseAction)
    {
        _apiClient = apiClient;
        _logger = logger;
        _browseAction = browseAction;
    }

    public ObservableCollection<GridColumn> Columns { get; } = [];

    public ObservableCollection<GridRow> Rows { get; } = [];

    public ObservableCollection<NewRowField> NewRow { get; } = [];

    public ExplorerTab? Tab
    {
        get => _currentTab;
        private set => this.RaiseAndSetIfChanged(ref _currentTab, value);
    }

    public string Title => $"Data · {Tab?.Title}";

    public bool IsReadOnly => _tableConnection?.ReadOnly == true;

    public bool HasPrimaryKey => _tableSchema?.Columns.Any(column => column.IsPrimaryKey) == true;

    public bool HasNoPrimaryKey => Tab is not null && !HasPrimaryKey;

    public bool CanAddRow => Tab is not null && !IsReadOnly && !_isFromCache && Columns.Count > 0;

    public bool IsFilterOpen
    {
        get => _isFilterOpen;
        private set => this.RaiseAndSetIfChanged(ref _isFilterOpen, value);
    }

    public bool IsAdding
    {
        get => _isAdding;
        private set => this.RaiseAndSetIfChanged(ref _isAdding, value);
    }

    public bool IsDeleteAsked => _deletingRow is not null;

    public bool IsReadOnlyNotice
    {
        get => _isReadOnlyNotice;
        private set => this.RaiseAndSetIfChanged(ref _isReadOnlyNotice, value);
    }

    public string DeleteText => $"This will permanently delete the selected row from {Tab?.Title}. This cannot be undone.";

    public string CacheText
    {
        get => _cacheText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _cacheText, value);
            this.RaisePropertyChanged(nameof(HasCacheText));
        }
    }

    public bool HasCacheText => CacheText.Length > 0;

    public string FooterText
    {
        get => _footerText;
        private set => this.RaiseAndSetIfChanged(ref _footerText, value);
    }

    public string Error
    {
        get => _errorText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _errorText, value);
            this.RaisePropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => Error.Length > 0;

    public string FilterLabel
    {
        get
        {
            var count = (Tab?.Filters.Count(row => row.IsEnabled) ?? 0)
                + (Tab is { IsConditionEnabled: true } tab && tab.Condition.Trim().Length > 0 ? 1 : 0);
            return count > 0 ? $"Filter ({count})" : "Filter";
        }
    }

    public IReadOnlyList<object> FilterPayload => Tab?.Filters.Select(row => row.Payload()).ToList() ?? [];

    public IReadOnlyList<object> SortPayload => Tab?.Sorts.Select(row => row.Payload()).ToList() ?? [];

    /// <summary>Points the card at a tab, or at nothing.</summary>
    public void Attach(ExplorerTab? tab)
    {
        Tab = tab;
        _tableConnection = tab?.Node.Connection;
        _tableSchema = tab?.Node.Table;
        _columnTypes.Clear();
        foreach (var column in _tableSchema?.Columns ?? []) _columnTypes[column.Name] = column.DataType;
        Columns.Clear();
        Rows.Clear();
        NewRow.Clear();
        IsAdding = IsFilterOpen = IsReadOnlyNotice = false;
        _deletingRow = null;
        _isFromCache = false;
        CacheText = Error = "";
        FooterText = "Total rows: -";
        RaiseState();
    }

    public void Load(DatabaseBrowseResultDto result)
    {
        _isFromCache = result.FromCache;
        Columns.Clear();
        foreach (var name in result.Columns)
        {
            var order = Tab?.Sorts.FirstOrDefault(sort => sort.Column == name)?.Order.Value;
            Columns.Add(new GridColumn(name, order switch { "asc" => "↑", "desc" => "↓", _ => "" }, WidthOf(name)));
        }

        Rows.Clear();
        foreach (var values in result.Rows)
        {
            var row = new GridRow();
            for (var index = 0; index < result.Columns.Count && index < values.Count; index++)
            {
                row.Cells.Add(new GridCell(row, result.Columns[index], values[index], WidthOf(result.Columns[index])));
            }

            Rows.Add(row);
        }

        CacheText = TableSql.CacheLabel(result.FromCache, result.CachedAt, result.CacheTtlSeconds, DateTimeOffset.Now);
        FooterText = $"Total rows: {result.Total} (showing {result.Rows.Count}{(result.Truncated ? ", truncated" : "")})";
        RaiseState();
    }

    public void Fail(string message)
    {
        Columns.Clear();
        Rows.Clear();
        CacheText = "";
        FooterText = "Total rows: -";
        Error = message;
        RaiseState();
    }

    public Task RefreshAsync()
    {
        Error = "";
        return _browseAction(true);
    }

    // ----- Filter and sort --------------------------------------------------

    public void ToggleFilter() => IsFilterOpen = !IsFilterOpen && Tab is not null;

    public void AddCondition()
    {
        if (Tab is null || Columns.Count == 0) return;
        Tab.Filters.Add(new FilterRow(ColumnNames(), _columnTypes, Tab.Filters.Count == 0));
    }

    public void RemoveCondition(FilterRow row) => Tab?.Filters.Remove(row);

    public void AddSort()
    {
        var free = ColumnNames().FirstOrDefault(name => Tab?.Sorts.All(sort => sort.Column != name) == true);
        if (free is not null) Tab!.Sorts.Add(new SortRow(ColumnNames(), free));
    }

    public void RemoveSort(SortRow row) => Tab?.Sorts.Remove(row);

    public Task ApplyAsync()
    {
        this.RaisePropertyChanged(nameof(FilterLabel));
        Error = "";
        return _browseAction(false);
    }

    public Task ClearAsync()
    {
        if (Tab is null) return Task.CompletedTask;
        Tab.Filters.Clear();
        Tab.Sorts.Clear();
        Tab.Condition = "";
        this.RaisePropertyChanged(nameof(Tab));
        return ApplyAsync();
    }

    /// <summary>A click on a header: ascending, descending, then unsorted.</summary>
    public Task CycleSortAsync(string column)
    {
        if (Tab is null) return Task.CompletedTask;
        var current = Tab.Sorts.FirstOrDefault(sort => sort.Column == column)?.Order.Value;
        Tab.Sorts.Clear();
        if (current != "desc") Tab.Sorts.Add(new SortRow(ColumnNames(), column, current == "asc"));
        return ApplyAsync();
    }

    // ----- Changes ----------------------------------------------------------

    public void StartEdit(GridCell cell)
    {
        if (IsReadOnly || !HasPrimaryKey || IsPrimaryKey(cell.Column) || _isMutating) return;
        foreach (var other in Rows.SelectMany(row => row.Cells)) other.IsEditing = false;
        cell.Draft = cell.Value is null ? "" : cell.Text;
        cell.IsEditing = true;
    }

    public Task CommitEditAsync(GridCell cell)
    {
        if (!cell.IsEditing) return Task.CompletedTask;
        cell.IsEditing = false;
        return cell.Draft == cell.Text ? Task.CompletedTask : UpdateCellAsync(cell, cell.Draft);
    }

    public Task SetNullAsync(GridCell cell)
    {
        if (_tableSchema?.Columns.FirstOrDefault(column => column.Name == cell.Column) is { IsNullable: false })
        {
            Error = $"Column {cell.Column} is NOT NULL.";
            return Task.CompletedTask;
        }

        return UpdateCellAsync(cell, null);
    }

    public Task SetEmptyAsync(GridCell cell) => UpdateCellAsync(cell, "");

    public Task SetNowAsync(GridCell cell)
    {
        var withTime = _columnTypes.GetValueOrDefault(cell.Column, "").Contains("time", StringComparison.OrdinalIgnoreCase);
        return UpdateCellAsync(cell, DateTime.Now.ToString(withTime ? "yyyy-MM-dd'T'HH:mm:ss" : "yyyy-MM-dd"));
    }

    public void StartAdd()
    {
        if (!CanAddRow) return;
        Error = "";
        NewRow.Clear();
        foreach (var name in ColumnNames()) NewRow.Add(new NewRowField(name));
        IsAdding = true;
    }

    public void CancelAdd() => IsAdding = false;

    public async Task InsertAsync()
    {
        if (Tab is not { } tab || !IsAdding || IsReadOnly) return;
        var columns = string.Join(", ", NewRow.Select(field => Quote(field.Column)));
        var values = string.Join(", ", NewRow.Select(field => IsPrimaryKey(field.Column) && field.Value.Length == 0
            ? "NULL"
            : TableSql.Literal(_tableConnection?.Provider, field.Value, _columnTypes.GetValueOrDefault(field.Column))));
        if (await MutateAsync($"INSERT INTO {Quote(tab.Node.TableName!)} ({columns}) VALUES ({values})", "The row could not be added.") is null) return;
        IsAdding = false;
        await _browseAction(true);
    }

    public void AskDelete(GridRow row)
    {
        Error = "";
        if (IsReadOnly)
        {
            IsReadOnlyNotice = true;
            return;
        }

        if (_isFromCache) return;
        if (!HasPrimaryKey)
        {
            Error = "No primary key, so the row cannot be deleted.";
            return;
        }

        _deletingRow = row;
        this.RaisePropertyChanged(nameof(IsDeleteAsked));
        this.RaisePropertyChanged(nameof(DeleteText));
    }

    public void CloseQuestion()
    {
        IsReadOnlyNotice = false;
        _deletingRow = null;
        this.RaisePropertyChanged(nameof(IsDeleteAsked));
    }

    public async Task DeleteAsync()
    {
        if (_deletingRow is not { } row || Tab is not { } tab || IsReadOnly) return;
        CloseQuestion();
        var affected = await MutateAsync($"DELETE FROM {Quote(tab.Node.TableName!)} WHERE {WhereOf(row)}", "The row could not be deleted.");
        if (affected is null) return;
        await _browseAction(true);
        if (affected == 0) Error = "Nothing was deleted. No row matched.";
    }

    private async Task UpdateCellAsync(GridCell cell, string? value)
    {
        if (Tab is not { } tab || !CanChange(cell)) return;
        var literal = value is null ? "NULL" : TableSql.Literal(_tableConnection?.Provider, value, _columnTypes.GetValueOrDefault(cell.Column));
        var sql = $"UPDATE {Quote(tab.Node.TableName!)} SET {Quote(cell.Column)} = {literal} WHERE {WhereOf(cell.Row)}";
        if (await MutateAsync(sql, "The change could not be saved.") is not null)
        {
            await _browseAction(true);
        }
        else
        {
            // What was typed stays in the box, so it is not lost.
            cell.Draft = value ?? "";
            cell.IsEditing = value is not null;
        }
    }

    private bool CanChange(GridCell cell)
    {
        Error = IsReadOnly ? "This connection is read-only, so data changes are disabled."
            : _isFromCache ? "This data is cached (database unreachable), so edits are disabled."
            : !HasPrimaryKey ? "No primary key, so the row cannot be updated."
            : IsPrimaryKey(cell.Column) ? "Primary key columns cannot be changed here."
            : "";
        return Error.Length == 0;
    }

    /// <summary>Runs one write on one row and answers the affected rows, or null when it failed.</summary>
    private async Task<int?> MutateAsync(string sql, string failure)
    {
        if (_tableConnection is not { } connection || _isMutating) return null;
        _isMutating = true;
        Error = "";
        try
        {
            var result = await _apiClient.RunDatabaseMutationAsync(connection.Id, sql, maxAffectedRows: 1, Tab?.Node.Database);
            if (result.Data is { } data && result.IsSuccess) return data.AffectedRows;
            Error = $"{failure} {result.Error}".Trim();
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "A row change failed");
            Error = failure;
            return null;
        }
        finally
        {
            _isMutating = false;
        }
    }

    private bool IsPrimaryKey(string column) =>
        _tableSchema?.Columns.Any(item => item.Name == column && item.IsPrimaryKey) == true;

    private double WidthOf(string column) => IsPrimaryKey(column) ? KeyWidth : ColumnWidth;

    private string WhereOf(GridRow row) =>
        TableSql.Where(_tableConnection?.Provider, row.Cells.Where(cell => IsPrimaryKey(cell.Column)), _columnTypes);

    private string Quote(string name) => DatabaseSql.QuoteIdentifier(_tableConnection?.Provider, name);

    private List<string> ColumnNames() => Columns.Select(column => column.Name).ToList();

    private void RaiseState()
    {
        this.RaisePropertyChanged(nameof(Title));
        this.RaisePropertyChanged(nameof(IsReadOnly));
        this.RaisePropertyChanged(nameof(HasNoPrimaryKey));
        this.RaisePropertyChanged(nameof(CanAddRow));
        this.RaisePropertyChanged(nameof(IsDeleteAsked));
        this.RaisePropertyChanged(nameof(FilterLabel));
    }
}
