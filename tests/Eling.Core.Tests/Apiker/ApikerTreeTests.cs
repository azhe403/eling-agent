using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerTreeTests
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    private static ApikerModule Module(string id, string? parentId, string? description = null) =>
        new(id, id, parentId, description, 0, Stamp, Stamp);

    private static ApikerSnapshot Snapshot(params ApikerModule[] modules) =>
        new(modules, [], [], [], []);

    [Fact]
    public void Build_RootsAndChildren_ProducesNestedNodes()
    {
        var snapshot = Snapshot(
            Module("root", null),
            Module("child", "root"),
            Module("grand", "child"),
            Module("other", null));

        var nodes = ApikerTree.Build(snapshot);

        Assert.Equal(2, nodes.Count);
        var root = Assert.Single(nodes, n => n.Id == "root");
        var child = Assert.Single(root.Children, n => n.Id == "child");
        Assert.Equal("grand", Assert.Single(child.Children).Id);
        Assert.Empty(Assert.Single(nodes, n => n.Id == "other").Children);
    }

    [Fact]
    public void Build_CarriesTheDescription_AndLeavesItNullWhenAbsent()
    {
        var snapshot = Snapshot(
            Module("described", null, "Acme Logistics"),
            Module("plain", null));

        var nodes = ApikerTree.Build(snapshot);

        Assert.Equal("Acme Logistics", Assert.Single(nodes, n => n.Id == "described").Description);
        Assert.Null(Assert.Single(nodes, n => n.Id == "plain").Description);
    }

    [Fact]
    public void Build_EveryLevel_IsNameAscendingIgnoringCase()
    {
        var snapshot = Snapshot(
            Module("skill", null),
            Module("eling-backend", null),
            Module("doc", null),
            Module("Eling API", null),
            Module("zeta", "skill"),
            Module("Alpha", "skill"),
            Module("beta", "skill"));

        var nodes = ApikerTree.Build(snapshot);

        Assert.Equal(["doc", "Eling API", "eling-backend", "skill"], nodes.Select(n => n.Name));
        var skill = Assert.Single(nodes, n => n.Name == "skill");
        Assert.Equal(["Alpha", "beta", "zeta"], skill.Children.Select(n => n.Name));
    }

    [Fact]
    public void Descendants_IncludesTransitiveChildren_NotSelf()
    {
        var snapshot = Snapshot(
            Module("root", null),
            Module("child", "root"),
            Module("grand", "child"),
            Module("other", null));

        var ids = ApikerTree.Descendants(snapshot, "root");

        Assert.Equal(["child", "grand"], ids);
        Assert.DoesNotContain("root", ids);
        Assert.DoesNotContain("other", ids);
    }

    [Fact]
    public void Move_ToDescendant_Refused()
    {
        var snapshot = Snapshot(Module("root", null), Module("child", "root"), Module("grand", "child"));

        Assert.Throws<InvalidOperationException>(() => ApikerTree.ValidateParent(snapshot, "root", "grand"));
    }

    [Fact]
    public void Move_ToSelf_Refused()
    {
        var snapshot = Snapshot(Module("root", null));

        Assert.Throws<InvalidOperationException>(() => ApikerTree.ValidateParent(snapshot, "root", "root"));
    }

    [Fact]
    public void Move_DepthEleven_Refused()
    {
        var modules = new List<ApikerModule> { Module("m0", null) };
        for (var i = 1; i <= 10; i++) modules.Add(Module($"m{i}", $"m{i - 1}"));

        Assert.Throws<InvalidOperationException>(() => ApikerTree.ValidateParent(Snapshot([.. modules]), "m0", "m10"));
    }

    [Fact]
    public void Move_ToUnrelatedRoot_Accepted()
    {
        var snapshot = Snapshot(
            Module("a", null), Module("a-child", "a"),
            Module("b", null), Module("b-child", "b"));

        ApikerTree.ValidateParent(snapshot, "a-child", "b");
    }
}
