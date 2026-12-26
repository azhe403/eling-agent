using System;
using System.Collections.Generic;
using System.Linq;
using Eling.Desktop.Models;

namespace Eling.Desktop.Formatting;

/// <summary>
/// One readable line for a tool call, such as "Read src/a.cs". The past tense is
/// used only once the tool has really run, so a call that still waits for approval
/// or was denied never reads as if it had happened.
/// </summary>
public static class ToolCallSummary
{
    private const int MaxSubjectLength = 140;

    private sealed record Phrase(
        string Present,
        string Past,
        string SubjectArgument,
        bool IsPath = false);

    private static readonly Dictionary<string, Phrase> Phrases = new(StringComparer.Ordinal)
    {
        ["shell"] = new("Run", "Ran", "command"),
        ["file_read"] = new("Read", "Read", "path"),
        ["file_write"] = new("Write", "Wrote", "path"),
        ["file_edit"] = new("Edit", "Edited", "path"),
        ["file_append"] = new("Append to", "Appended to", "path"),
        ["file_delete"] = new("Delete", "Deleted", "path"),
        ["file_search"] = new("Search files for", "Searched files for", "pattern"),
        ["glob"] = new("Find files", "Found files", "pattern"),
        ["directory_list"] = new("List", "Listed", "path"),
        ["directory_create"] = new("Create folder", "Created folder", "path"),
        ["path_test"] = new("Check", "Checked", "path"),
        ["codebase_search"] = new("Search code for", "Searched code for", "query"),
        ["memory_search"] = new("Search memories for", "Searched memories for", "query"),
        ["memory_save"] = new("Save memory", "Saved memory", "content"),
        ["db_query"] = new("Run query", "Ran query", "sql"),

        // Claude Code's own tools.
        ["Bash"] = new("Run", "Ran", "command"),
        ["Read"] = new("Read", "Read", "file_path", IsPath: true),
        ["Write"] = new("Write", "Wrote", "file_path", IsPath: true),
        ["Edit"] = new("Edit", "Edited", "file_path", IsPath: true),
        ["NotebookEdit"] = new("Edit notebook", "Edited notebook", "notebook_path", IsPath: true),
        ["Glob"] = new("Find files", "Found files", "pattern"),
        ["Grep"] = new("Search files for", "Searched files for", "pattern"),
        ["WebSearch"] = new("Search the web for", "Searched the web for", "query"),
        ["WebFetch"] = new("Fetch", "Fetched", "url"),
        ["Task"] = new("Run subagent", "Ran subagent", "description"),
        ["Agent"] = new("Run subagent", "Ran subagent", "description")
    };

    /// <param name="workspace">The chat's workspace; absolute paths inside it are shown relative to it.</param>
    public static string Describe(string toolName, IReadOnlyList<ToolArgument> arguments, bool hasRun, string? workspace = null)
    {
        if (toolName == "codebase_index") return DescribeIndex(arguments, hasRun);
        if (!Phrases.TryGetValue(toolName, out var phrase))
        {
            return (hasRun ? "Used " : "Use ") + VisibleText.Mark(toolName);
        }

        var verb = hasRun ? phrase.Past : phrase.Present;
        if (toolName == "memory_save") verb += MemoryScope(arguments);

        // With a repeated name it is not certain which value runs, so name none of them.
        var subject = arguments.FirstOrDefault(argument => argument.Name == phrase.SubjectArgument);
        if (subject?.Occurrences > 1) return $"{verb} ({toolName}, \"{subject.Name}\" sent {subject.Occurrences} times)";
        if (string.IsNullOrWhiteSpace(subject?.Value)) return $"{verb} ({toolName})";
        var text = phrase.IsPath ? VisibleText.Mark(WorkspacePath.Shorten(subject.Value, workspace)) : subject.DisplayValue;
        return $"{verb} {SingleLine(text)}";
    }

    private static string DescribeIndex(IReadOnlyList<ToolArgument> arguments, bool hasRun)
    {
        var isPartial = arguments.Any(argument => argument.Name == "paths" && argument.Value != "null");
        var isFull = arguments.Any(argument => argument.Name == "full" && argument.Value == "true");
        var verb = isFull
            ? hasRun ? "Rebuilt the code index of" : "Rebuild the code index of"
            : hasRun ? "Updated the code index of" : "Update the code index of";
        return $"{verb} {(isPartial ? "selected folders" : "the workspace")}";
    }

    private static string MemoryScope(IReadOnlyList<ToolArgument> arguments)
    {
        var scopes = arguments.Where(argument => argument.Name == "scope").ToList();
        return scopes.Count == 0 ? "" : $" ({string.Join(", ", scopes.Select(scope => SingleLine(scope.DisplayValue)))})";
    }

    private static string SingleLine(string value)
    {
        var lines = value.Trim().Split('\n');
        var line = lines[0].Length > MaxSubjectLength ? lines[0][..MaxSubjectLength] + "…" : lines[0];
        return lines.Length == 1 ? line : $"{line} … (+{lines.Length - 1} more {(lines.Length == 2 ? "line" : "lines")})";
    }
}
