using Eling.Core.Scope;

using Xunit;

namespace Eling.Core.Tests;

public sealed class SkillSourceDiscoveryTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "eling-home-" + Guid.NewGuid().ToString("N"));

    private void WriteSkill(string root, string name)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), $"---\nname: {name}\ndescription: d\n---\n# {name}\n");
    }

    [Fact]
    public void Discovers_only_skill_shaped_folders_under_the_home()
    {
        WriteSkill(Path.Combine(_home, ".config", "opencode", "skills"), "alpha");
        WriteSkill(Path.Combine(_home, ".claude", "skills"), "beta");
        Directory.CreateDirectory(Path.Combine(_home, ".gemini", "skills", "notes")); // no SKILL.md
        WriteSkill(Path.Combine(_home, ".agents", "skills"), "managed");              // catalog, excluded

        var sources = SkillSourceDiscovery.Discover(_home);

        Assert.Equal(["claude", "opencode"], sources.Select(s => s.Key).ToArray());
        Assert.Equal(Path.GetFullPath(Path.Combine(_home, ".claude", "skills")), sources[0].RootPath);
    }

    [Fact]
    public void Extra_roots_are_included_with_derived_keys()
    {
        var extra = Path.Combine(_home, "custom-agent", "skills");
        WriteSkill(extra, "gamma");

        var sources = SkillSourceDiscovery.Discover(_home, [extra]);

        Assert.Contains(sources, s => s.Key == "custom-agent" && s.RootPath == Path.GetFullPath(extra));
    }

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }
}
