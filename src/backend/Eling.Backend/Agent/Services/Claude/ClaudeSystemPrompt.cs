using System.Text;
using Eling.Core.Exceptions;
using Eling.Core.FileSystem;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// The project's instructions and the recalled memories. Claude Code runs without any settings file,
/// and then it does not read the project's instructions itself.
/// </summary>
public static class ClaudeSystemPrompt
{
    /// <summary>More would fill the context of every request of the chat.</summary>
    public const int MaxInstructionsLength = 64 * 1024;

    private static readonly string[] FileNames = ["CLAUDE.md", "AGENTS.md"];

    /// <summary>Null when there is nothing to add.</summary>
    public static async Task<string?> BuildAsync(string workspace, string? recalledContext, ILogger logger, CancellationToken ct)
    {
        var prompt = new StringBuilder();
        foreach (var name in FileNames)
        {
            if (await ReadAsync(workspace, name, logger, ct) is { } instructions)
            {
                prompt.Append("Instructions for this project, from its ").Append(name).Append(":\n\n").Append(instructions).Append("\n\n");
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(recalledContext))
        {
            prompt.Append("Memories that Eling keeps for the user:\n").Append(recalledContext);
        }

        return prompt.Length > 0 ? prompt.ToString() : null;
    }

    private static async Task<string?> ReadAsync(string workspace, string name, ILogger logger, CancellationToken ct)
    {
        try
        {
            // A link in a repository could otherwise put any file of the user into the prompt.
            var path = new WorkspaceLinkGuard(workspace, logger).Resolve(name);
            if (!File.Exists(path))
            {
                return null;
            }

            using var reader = new StreamReader(path);
            var buffer = new char[MaxInstructionsLength + 1];
            var length = await reader.ReadBlockAsync(buffer, ct);
            if (length <= MaxInstructionsLength)
            {
                return new string(buffer, 0, length);
            }

            logger.LogWarning("{File} is longer than {Limit} characters; Claude Code gets only its first part", name, MaxInstructionsLength);
            return $"{new string(buffer, 0, MaxInstructionsLength)}\n[The rest of {name} is left out because it is too long.]";
        }
        catch (Exception ex) when (ex is PathSandboxException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "{File} is not given to Claude Code", name);
            return null;
        }
    }
}
