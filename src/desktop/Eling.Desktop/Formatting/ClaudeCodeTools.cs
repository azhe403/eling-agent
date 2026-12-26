using System;
using System.Collections.Generic;

namespace Eling.Desktop.Formatting;

/// <summary>
/// The tools of Claude Code that a chat can use, with a label for each field they take. Labels
/// belong to one tool: a field that this tool does not have stays quoted, exactly as it was sent.
/// </summary>
public static class ClaudeCodeTools
{
    private static readonly Dictionary<string, string> Subagent = new(StringComparer.Ordinal)
    {
        ["description"] = "Description",
        ["prompt"] = "Prompt",
        ["subagent_type"] = "Agent type",
        ["model"] = "Model",
        ["run_in_background"] = "Run in background"
    };

    private static readonly Dictionary<string, Dictionary<string, string>> Labels = new(StringComparer.Ordinal)
    {
        ["Bash"] = new(StringComparer.Ordinal)
        {
            ["command"] = "Command",
            ["description"] = "Description",
            ["timeout"] = "Timeout in milliseconds",
            ["run_in_background"] = "Run in background",
            ["dangerouslyDisableSandbox"] = "Run without the sandbox"
        },
        ["Read"] = new(StringComparer.Ordinal)
        {
            ["file_path"] = "File",
            ["offset"] = "First line",
            ["limit"] = "Number of lines",
            ["pages"] = "Pages"
        },
        ["Write"] = new(StringComparer.Ordinal)
        {
            ["file_path"] = "File",
            ["content"] = "Content"
        },
        ["Edit"] = new(StringComparer.Ordinal)
        {
            ["file_path"] = "File",
            ["old_string"] = "Old text",
            ["new_string"] = "New text",
            ["replace_all"] = "Replace all matches"
        },
        ["NotebookEdit"] = new(StringComparer.Ordinal)
        {
            ["notebook_path"] = "Notebook",
            ["cell_id"] = "Cell",
            ["cell_type"] = "Cell type",
            ["edit_mode"] = "Kind of change",
            ["new_source"] = "New text"
        },
        ["Glob"] = new(StringComparer.Ordinal)
        {
            ["pattern"] = "Pattern",
            ["path"] = "Folder"
        },
        ["Grep"] = new(StringComparer.Ordinal)
        {
            ["pattern"] = "Pattern",
            ["path"] = "File or folder",
            ["glob"] = "File filter",
            ["type"] = "File type",
            ["output_mode"] = "Output",
            ["head_limit"] = "Result limit",
            ["multiline"] = "Match across lines"
        },
        ["WebSearch"] = new(StringComparer.Ordinal)
        {
            ["query"] = "Query",
            ["allowed_domains"] = "Only these sites",
            ["blocked_domains"] = "Without these sites"
        },
        ["WebFetch"] = new(StringComparer.Ordinal)
        {
            ["url"] = "Address",
            ["prompt"] = "Prompt"
        },
        ["Task"] = Subagent,
        // Newer versions of Claude Code report the same tool under this name.
        ["Agent"] = Subagent
    };

    public static bool IsKnown(string toolName) => Labels.ContainsKey(toolName);

    /// <summary>Null when the tool has no such field.</summary>
    public static string? FindLabel(string toolName, string field) => Labels.GetValueOrDefault(toolName)?.GetValueOrDefault(field);
}
