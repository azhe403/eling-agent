using Eling.Backend.Agent.Infrastructure.ClaudeCode;
using Eling.Core.FileSystem;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Creates the files of each turn in the Eling data folder. The backend holds a lock for each of its
/// folders, which the system releases when it ends, so the next start knows what a crash has left.
/// </summary>
public sealed class ClaudeTurnFileStore(
    string dataDirectory,
    string fallbackDirectory,
    ILogger<ClaudeTurnFileStore> logger)
{
    private const string NamePrefix = "eling-claude-";

    private readonly string _turnsDirectory = Path.Combine(dataDirectory, "claude-turns");

    /// <param name="workspace">The folder of the chat, or null for a run that has none.</param>
    public ClaudeTurnFiles Create(string? workspace = null)
    {
        var name = $"{NamePrefix}{Guid.NewGuid():N}";

        // Claude Code reads files inside the workspace without asking, and the secret must not be one.
        if (workspace is null || !new WorkspaceLinkGuard(workspace, logger).Allows(_turnsDirectory))
        {
            try
            {
                Directory.CreateDirectory(_turnsDirectory);
                return new ClaudeTurnFiles(Path.Combine(_turnsDirectory, name), logger);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The Eling data folder cannot hold the files of a Claude Code turn; the temporary folder is used");
            }
        }

        return new ClaudeTurnFiles(Path.Combine(fallbackDirectory, name), logger);
    }

    /// <summary>Ends and deletes what backends that no longer run have left. Turns of others stay.</summary>
    public void RemoveLeftovers()
    {
        foreach (var root in new[] { _turnsDirectory, fallbackDirectory }.Where(Directory.Exists))
        {
            foreach (var directory in Directory.EnumerateDirectories(root, NamePrefix + "*"))
            {
                if (Guid.TryParseExact(Path.GetFileName(directory)[NamePrefix.Length..], "N", out _))
                {
                    RemoveLeftover(directory);
                }
            }
        }
    }

    private void RemoveLeftover(string directory)
    {
        try
        {
            using var owner = ClaudeTurnFiles.Lock(directory);
            ClaudeProcessMarker.KillAll(Path.GetFileName(directory), logger);
            Directory.Delete(directory, recursive: true);
            File.Delete(owner.Name);
            logger.LogInformation("Removed the files of a Claude Code turn that a backend left behind");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogInformation("The files of a Claude Code turn stay, because a backend still uses them or they cannot be deleted ({Reason})", ex.GetType().Name);
        }
    }
}
