using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Models;

/// <summary>One tool argument, unescaped and complete, as shown to the user.</summary>
/// <param name="Name">The name exactly as the model sent it.</param>
/// <param name="Value">The unescaped value.</param>
/// <param name="Occurrence">Which one this is, from 1, when the same name was sent more than once.</param>
/// <param name="Occurrences">How often the name was sent.</param>
/// <param name="ToolName">The tool it was sent to, exactly as named.</param>
public sealed record ToolArgument(
    string Name,
    string Value,
    int Occurrence = 1,
    int Occurrences = 1,
    string ToolName = "")
{
    // The box shows about 16 lines. Counted on the low side, for a narrow window.
    private const int VisibleLines = 12;
    private const int CharactersPerLine = 60;

    private static readonly Dictionary<string, string> Labels = new(StringComparer.Ordinal)
    {
        ["command"] = "Command",
        ["workingDirectory"] = "Working directory",
        ["timeoutSeconds"] = "Timeout in seconds",
        ["maxOutputChars"] = "Output limit in characters",
        ["path"] = "Path",
        ["content"] = "Content",
        ["oldString"] = "Old text",
        ["newString"] = "New text",
        ["replaceAll"] = "Replace all matches",
        ["overwrite"] = "Overwrite",
        ["connectionId"] = "Connection",
        ["database"] = "Database",
        ["sql"] = "SQL",
        ["maxRows"] = "Row limit",
        ["scope"] = "Scope",
        ["project"] = "Project",
        ["type"] = "Type",
        ["tags"] = "Tags",
        ["source"] = "Source",
        ["full"] = "Full rebuild",
        ["paths"] = "Folders"
    };

    /// <summary>A plain label for a known name only. Any other name is quoted as sent, so "Command" cannot pose as "command".</summary>
    public string Label
    {
        get
        {
            var known = ClaudeCodeTools.IsKnown(ToolName) ? ClaudeCodeTools.FindLabel(ToolName, Name) : Labels.GetValueOrDefault(Name);
            var label = known ?? $"\"{VisibleText.Mark(Name)}\"";
            return Occurrences > 1 ? $"{label} (sent {Occurrences} times, number {Occurrence})" : label;
        }
    }

    public string DisplayValue { get; } = VisibleText.Mark(Value);

    /// <summary>The full size, when part of the value is outside the box; otherwise empty.</summary>
    public string SizeHint
    {
        get
        {
            var lines = DisplayValue.Split('\n');
            var needed = lines.Sum(line => 1 + line.Length / CharactersPerLine);
            return needed <= VisibleLines
                ? ""
                : string.Create(CultureInfo.InvariantCulture, $"{lines.Length} lines, {DisplayValue.Length:N0} characters: scroll to see all");
        }
    }

    /// <summary>The replaced and replacing text of an edit are tinted like a diff.</summary>
    public string BackgroundColor => (ToolName, Name) switch
    {
        ("Edit", "old_string") => "#2a1517",
        ("Edit", "new_string") or ("NotebookEdit", "new_source") => "#12251a",
        (_, "oldString") => "#2a1517",
        (_, "newString") => "#12251a",
        _ => "#0f0f11"
    };
}
