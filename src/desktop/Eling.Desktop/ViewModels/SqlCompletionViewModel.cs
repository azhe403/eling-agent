using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Eling.Core.Database.SqlCompletion;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>The suggestion list of the SQL editor, answered by the backend.</summary>
public sealed partial class SqlCompletionViewModel : ViewModelBase
{
    private readonly ElingApiClient _apiClient;

    private bool _isOpen;
    private int _selectedIndex;
    private int _requestGeneration;

    public SqlCompletionViewModel(ElingApiClient apiClient)
    {
        _apiClient = apiClient;
    }

    public ObservableCollection<SqlCompletionItem> Items { get; } = [];

    public bool IsOpen
    {
        get => _isOpen;
        private set => this.RaiseAndSetIfChanged(ref _isOpen, value);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedIndex, value);
    }

    public async Task RequestAsync(
        string connectionId,
        string? database,
        string textBeforeCaret,
        IReadOnlyList<string> lastColumns)
    {
        var generation = ++_requestGeneration;
        var result = await _apiClient.CompleteSqlAsync(connectionId, textBeforeCaret, database, lastColumns);
        // A newer request or a closed list wins over a late answer.
        if (generation != _requestGeneration) return;

        Items.Clear();
        foreach (var item in result.Value ?? []) Items.Add(item);
        SelectedIndex = 0;
        IsOpen = Items.Count > 0;
    }

    public void Close()
    {
        _requestGeneration++;
        IsOpen = false;
    }

    public void Move(int step)
    {
        if (Items.Count > 0) SelectedIndex = (SelectedIndex + step + Items.Count) % Items.Count;
    }

    /// <summary>Puts the chosen suggestion in place of the word before the caret.</summary>
    public SqlEdit? Accept(string text, int caret)
    {
        if (!IsOpen || SelectedIndex < 0 || SelectedIndex >= Items.Count) return null;
        var insert = SnippetStop().Replace(Items[SelectedIndex].InsertText, "$1");
        Close();

        var end = caret < text.Length ? caret : text.Length;
        var start = end;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_')) start--;
        return new SqlEdit(text[..start] + insert + text[end..], start + insert.Length);
    }

    // The suggestions can carry editor snippet marks such as $0 or ${1:name}.
    [GeneratedRegex(@"\$\{\d+:([^}]*)\}|\$\{?\d+\}?")]
    private static partial Regex SnippetStop();
}
