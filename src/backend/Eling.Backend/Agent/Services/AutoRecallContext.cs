using System.Text;
using Eling.Backend.Agent.Ports;
using Eling.Core.Recall;
using Eling.Core.Skill;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// The memories, skills and index status put in the system prompt of a chat, so that context does
/// not depend on the model remembering to call recall.
/// </summary>
public static class AutoRecallContext
{
    /// <summary>Null when recall failed; the next turn then tries again.</summary>
    public static async Task<string?> BuildAsync(
        AgentWorkspace workspace,
        string message,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            var topics = new List<string> { message, "standing rules", "preferences", "decisions", "lessons", "recent work", "conventions", "recently touched work" };
            var recalled = await workspace.Recall.RecallAsync(
                new RecallContext(topics, null, workspace.Root), 10, 10, "merged", ct);

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("=== AUTO-RECALLED CONTEXT (server-side, first turn) ===");
            if (recalled.RecallMemories.Count > 0)
            {
                sb.AppendLine("Recalled memories:");
                foreach (var m in recalled.RecallMemories)
                {
                    sb.AppendLine($"- [{m.Memory.Type}] {Truncate(m.Memory.Content, 200)}");
                }
            }

            if (recalled.StandingMemories is { Count: > 0 })
            {
                sb.AppendLine("Standing (rules/preferences/decisions/lessons):");
                foreach (var m in recalled.StandingMemories)
                {
                    sb.AppendLine($"- [{m.Memory.Type}] {Truncate(m.Memory.Content, 200)}");
                }
            }

            if (recalled.Skills is { Count: > 0 })
            {
                sb.AppendLine("=== AUTO-RECALLED SKILLS ===");
                foreach (var s in recalled.Skills)
                {
                    sb.AppendLine($"- [{s.Name}] {s.Description} ({s.Path}, origin:{s.Origin.WireName})");
                }
            }

            if (recalled.RecentMemories.Count > 0)
            {
                sb.AppendLine("Recent:");
                foreach (var m in recalled.RecentMemories.Take(5))
                {
                    sb.AppendLine($"- [{m.Memory.Type}] {Truncate(m.Memory.Content, 200)}");
                }
            }

            await AppendCodebaseStatusAsync(sb, workspace, logger, ct);
            sb.AppendLine("=== END AUTO-RECALLED CONTEXT ===");
            return sb.ToString();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Auto-recall failed");
            return null;
        }
    }

    private static async Task AppendCodebaseStatusAsync(
        StringBuilder sb,
        AgentWorkspace workspace,
        ILogger logger,
        CancellationToken ct)
    {
        try
        {
            var stats = await workspace.CodebaseIndex.GetStatsAsync(ct);
            sb.AppendLine($"Codebase index: files={stats.FileCount}, chunks={stats.ChunkCount}, lastIndexed={stats.LastIndexedAt}, db={stats.DbPath}");
            if (stats.FileCount == 0)
            {
                sb.AppendLine("No codebase index yet. ASK the user for approval before running codebase_index.");
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Codebase status failed during auto-recall");
        }
    }

    private static string Truncate(string content, int max) =>
        string.IsNullOrEmpty(content) || content.Length <= max ? content : content[..max] + "...";
}
