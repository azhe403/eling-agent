using System.Text.Json;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Agent.Services;

/// <summary>
/// Saved allow patterns in one file that several Eling processes may share. It is read on every use, and
/// a file that cannot be read allows nothing and is never overwritten.
/// </summary>
public sealed class AllowRuleStore(
    string dataDir,
    ILogger<AllowRuleStore> logger)
{
    private readonly string _filePath = Path.Combine(dataDir, "agent-allow-rules.json");
    private readonly object _gate = new();

    /// <summary>The saved patterns; nothing when the file cannot be read.</summary>
    public IReadOnlyList<string> List() => TryList() ?? [];

    /// <summary>The saved patterns, or null when the file cannot be read.</summary>
    public IReadOnlyList<string>? TryList()
    {
        lock (_gate)
        {
            return Load() is { } document ? document.Patterns ?? [] : null;
        }
    }

    /// <summary>False when nothing could be saved.</summary>
    public bool Add(IReadOnlyList<string> patterns) =>
        Change(saved => saved.AddRange(patterns.Select(p => p.Trim()).Except(saved).Distinct().ToList()));

    public bool Remove(string pattern) => Change(saved => saved.Remove(pattern));

    /// <summary>
    /// Swaps one saved pattern for another in a single write. An invalid replacement is refused before the
    /// file is touched, so the old pattern never disappears without its replacement.
    /// </summary>
    public PatternEditResult Replace(string pattern, string replacement)
    {
        if (AllowPattern.Parse(replacement) is null) return PatternEditResult.InvalidPattern;
        var text = replacement.Trim();
        lock (_gate)
        {
            try
            {
                using var fileLock = ProviderFileLock.Acquire(_filePath, logger);
                if (Load() is not { } document) return PatternEditResult.NotSaved;
                var index = document.Patterns.IndexOf(pattern);
                if (index < 0) return PatternEditResult.NotFound;
                document.Patterns[index] = text;
                document.Patterns = document.Patterns.Distinct(StringComparer.Ordinal).ToList();
                Write(document);
                return PatternEditResult.Edited;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The allow pattern could not be replaced in {Path}", _filePath);
                return PatternEditResult.NotSaved;
            }
        }
    }

    private bool Change(Action<List<string>> change)
    {
        lock (_gate)
        {
            try
            {
                using var fileLock = ProviderFileLock.Acquire(_filePath, logger);
                if (Load() is not { } document) return false;
                change(document.Patterns);
                Write(document);
                return true;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The allow patterns could not be saved to {Path}", _filePath);
                return false;
            }
        }
    }

    private void Write(AllowRuleDocument document)
    {
        var temporary = _filePath + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, JsonDefaults.Shared));
        File.Move(temporary, _filePath, overwrite: true);
    }

    private AllowRuleDocument? Load()
    {
        try
        {
            return File.Exists(_filePath)
                ? JsonSerializer.Deserialize<AllowRuleDocument>(File.ReadAllText(_filePath), JsonDefaults.Shared)
                : new AllowRuleDocument();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The allow patterns in {Path} cannot be read, so every command is asked", _filePath);
            return null;
        }
    }
}
