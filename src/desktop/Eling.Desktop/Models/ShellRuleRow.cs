using System;
using System.Threading.Tasks;

namespace Eling.Desktop.Models;

/// <summary>One allowed directory or blocked command.</summary>
public sealed class ShellRuleRow(
    string text,
    bool isEnabled,
    DateTimeOffset? createdAt,
    Func<string, bool, Task> setEnabled,
    Func<string, Task> delete)
{
    public string Text { get; } = text;
    public bool IsEnabled { get; } = isEnabled;
    public string AddedText { get; } = createdAt is { } added ? $"Added {added.ToLocalTime():yyyy-MM-dd HH:mm}" : "";
    public string ToggleLabel => $"Use {Text}";
    public string DeleteLabel => $"Delete {Text}";

    public Task Toggle() => setEnabled(Text, !IsEnabled);

    public Task Delete() => delete(Text);
}
