using System;
using System.Threading.Tasks;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One saved allow pattern. The chat's Rules list only shows and removes it; the Settings page also edits it
/// in place, with the reason of a refused replacement kept on the row.
/// </summary>
public sealed class AllowRuleRow(
    string pattern,
    Func<AllowRuleRow, Task> remove,
    Func<AllowRuleRow, Task> saveEdit) : ReactiveObject
{
    private bool _isEditing;
    private string _editText = "";

    public string Pattern { get; } = pattern;

    public bool IsEditing
    {
        get => _isEditing;
        private set => this.RaiseAndSetIfChanged(ref _isEditing, value);
    }

    /// <summary>The text in the edit box; the saved pattern stays until the replacement is saved.</summary>
    public string EditText
    {
        get => _editText;
        set => this.RaiseAndSetIfChanged(ref _editText, value);
    }

    public ControlMessage EditMessage { get; } = new();

    public void BeginEdit()
    {
        EditText = Pattern;
        EditMessage.Clear();
        IsEditing = true;
    }

    public void CancelEdit()
    {
        EditMessage.Clear();
        IsEditing = false;
    }

    public Task RemoveAsync() => remove(this);

    public Task SaveEditAsync() => saveEdit(this);
}
