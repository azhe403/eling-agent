using Eling.Core.Scope;

namespace Eling.Core.Skill;

/// <summary>
/// The single resolver from a stored <c>body_path</c> to an absolute file
/// path: catalog rows resolve under the catalog, sourced rows under the
/// source root recorded with their index row.
/// </summary>
public static class SkillPathResolver
{
    /// <summary>
    /// Absolute path for <paramref name="bodyPath"/>, or <c>null</c> when the
    /// row is sourced but its root is unknown (never fall back to the catalog,
    /// which would point at the wrong file). <paramref name="catalogRoot"/>
    /// defaults to <see cref="SkillCatalogPaths.CatalogDirectory"/> — the base
    /// <c>body_path</c> is stored against (e.g. <c>skills/{name}/SKILL.md</c>) —
    /// and exists so a host scanning a different catalog (tests, an external
    /// root) resolves against its own root.
    /// </summary>
    public static string? Resolve(
        string? sourceUpstream,
        string? sourceRoot,
        string bodyPath,
        string? catalogRoot = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bodyPath);
        var relative = bodyPath.Replace('/', Path.DirectorySeparatorChar);
        var root = string.IsNullOrEmpty(sourceUpstream)
            ? catalogRoot ?? SkillCatalogPaths.CatalogDirectory
            : sourceRoot;
        return string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(Path.Combine(root, relative));
    }
}
