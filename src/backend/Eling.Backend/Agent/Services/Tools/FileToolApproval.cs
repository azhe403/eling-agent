using System.Globalization;
using System.Text;
using System.Text.Json;
using Eling.Backend.Agent.Ports;
using Eling.Core.FileSystem;

namespace Eling.Backend.Agent.Services.Tools;

/// <summary>The approval of a file tool: names the place that really changes, with links resolved.</summary>
public static class FileToolApproval
{
    /// <param name="toolName">The tool, which is also what a session grant covers.</param>
    /// <param name="action">What happens to the target: "Permanently deletes".</param>
    /// <param name="workspaceRoot">The chat's workspace; null when the tool is not bound to one.</param>
    /// <param name="argumentsJson">The call's arguments, with the target in <c>path</c>.</param>
    /// <exception cref="Eling.Core.Exceptions.PathSandboxException">The target is outside the workspace.</exception>
    public static ValueTask<ToolApproval?> For(string toolName, string action, string? workspaceRoot, string argumentsJson)
    {
        using var arguments = JsonDocument.Parse(argumentsJson);
        var path = arguments.RootElement.TryGetProperty("path", out var value) ? value.GetString() : null;
        var target = string.IsNullOrWhiteSpace(path) || workspaceRoot is null
            ? "a path in the workspace"
            : new WorkspaceLinkGuard(workspaceRoot).Resolve(path);
        return new(new ToolApproval($"{action} {ToVisible(target)}", toolName));
    }

    /// <summary>Writes out characters that could hide or reorder text, such as line breaks and direction marks.</summary>
    public static string ToVisible(string text)
    {
        var visible = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            var isHidden = char.GetUnicodeCategory(c) is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator;
            visible.Append(isHidden ? $"\\u{(int)c:X4}" : c.ToString());
        }

        return visible.ToString();
    }
}
