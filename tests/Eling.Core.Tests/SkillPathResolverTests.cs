using Eling.Core.Scope;
using Eling.Core.Skill;

using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillPathResolverTests
{
    [Theory]
    [InlineData(null, null, "skills/a/SKILL.md")]
    [InlineData("", null, "skills/a/SKILL.md")]
    public void Catalog_rows_resolve_under_the_catalog(string? upstream, string? root, string body)
    {
        var resolved = SkillPathResolver.Resolve(upstream, root, body);

        Assert.Equal(
            Path.GetFullPath(Path.Combine(SkillCatalogPaths.CatalogDirectory, "skills", "a", "SKILL.md")),
            resolved);
    }

    [Fact]
    public void Sourced_rows_resolve_under_their_root()
    {
        var root = Path.Combine(Path.GetTempPath(), "agent-root");

        Assert.Equal(
            Path.GetFullPath(Path.Combine(root, "skills", "a", "SKILL.md")),
            SkillPathResolver.Resolve("opencode", root, "skills/a/SKILL.md"));
    }

    [Fact]
    public void Sourced_rows_without_a_root_resolve_to_null()
        => Assert.Null(SkillPathResolver.Resolve("opencode", null, "skills/a/SKILL.md"));

    [Fact]
    public void Catalog_root_can_be_overridden_by_the_host()
    {
        var own = Path.Combine(Path.GetTempPath(), "own-catalog");

        Assert.Equal(
            Path.GetFullPath(Path.Combine(own, "skills", "a", "SKILL.md")),
            SkillPathResolver.Resolve(null, null, "skills/a/SKILL.md", own));
    }
}
