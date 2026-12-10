namespace Eling.Core.Scope;

/// <summary>
/// Structural discovery of local agentic skill sources: any shallow
/// <c>skills</c> directory under the user home (<c>~/&lt;agent&gt;/skills</c> or
/// <c>~/.config/&lt;agent&gt;/skills</c>) that holds at least one
/// <c>{name}/SKILL.md</c> folder. The <c>&lt;agent&gt;</c> segment becomes the
/// source key. Nothing is created, downloaded, or swept deeper.
/// </summary>
public static class SkillSourceDiscovery
{
    private const string SkillsFolderName = "skills";
    private const string SkillFileName = "SKILL.md";

    /// <summary>
    /// Discovers source roots for <paramref name="userHome"/> (default: the
    /// real user profile) plus optional <paramref name="extraRoots"/>.
    /// Returns descriptors sorted by key; roots that do not exist or hold no
    /// skill folder are skipped, and the Eling catalog is always excluded.
    /// </summary>
    public static IReadOnlyList<SkillSourceDescriptor> Discover(
        string? userHome = null,
        IEnumerable<string>? extraRoots = null)
    {
        var home = string.IsNullOrWhiteSpace(userHome)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Path.GetFullPath(userHome);

        var candidates = new List<string>();
        foreach (var parent in new[] { home, Path.Combine(home, ".config") })
        {
            if (!Directory.Exists(parent))
            {
                continue;
            }

            foreach (var agentDir in Directory.EnumerateDirectories(parent).OrderBy(d => d, StringComparer.Ordinal))
            {
                candidates.Add(Path.Combine(agentDir, SkillsFolderName));
            }
        }

        if (extraRoots is not null)
        {
            candidates.AddRange(extraRoots);
        }

        var catalog = Path.GetFullPath(Path.Combine(home, SkillCatalogPaths.AgentsDirName, SkillsFolderName));
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<SkillSourceDescriptor>();
        foreach (var candidate in candidates)
        {
            var full = Path.GetFullPath(candidate);
            if (!Directory.Exists(full))
            {
                continue;
            }

            if (string.Equals(full, catalog, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seenRoots.Add(full))
            {
                continue;
            }

            if (!Directory.EnumerateDirectories(full).Any(d => File.Exists(Path.Combine(d, SkillFileName))))
            {
                continue;
            }

            var baseKey = ToKebab(Path.GetFileName(Path.GetDirectoryName(full)));
            var key = baseKey;
            var suffix = 2;
            while (!seenKeys.Add(key))
            {
                key = $"{baseKey}-{suffix++}";
            }

            result.Add(new SkillSourceDescriptor(key, full));
        }

        return result.OrderBy(r => r.Key, StringComparer.Ordinal).ToList();
    }

    private static string ToKebab(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "extra";
        }

        var chars = new List<char>(value.Length);
        foreach (var c in value.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                chars.Add(c);
            }
            else if (chars.Count > 0 && chars[^1] != '-')
            {
                chars.Add('-');
            }
        }

        var key = new string(chars.ToArray()).Trim('-');
        return key.Length == 0 ? "extra" : key;
    }
}
