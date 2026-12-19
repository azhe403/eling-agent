using System.Text;
using Eling.Core.Backup;

namespace Eling.Core.Tests;

public class CanonicalJsonTests
{
    private sealed record Sample(
        string Name,
        int Count,
        IReadOnlyList<string> Ordered,
        string? Missing);

    [Fact]
    public void Serialize_SortsObjectKeysAndKeepsArrayOrder()
    {
        var json = CanonicalJson.Serialize(new Sample("x", 2, ["b", "a"], null));

        Assert.Equal(
            "{\n  \"count\": 2,\n  \"name\": \"x\",\n  \"ordered\": [\n    \"b\",\n    \"a\"\n  ]\n}\n",
            json);
    }

    [Fact]
    public void Serialize_UsesLfAndIsStable()
    {
        var value = new Sample("line", 1, ["one"], "kept");

        var first = CanonicalJson.Serialize(value);
        var second = CanonicalJson.Serialize(value);

        Assert.Equal(first, second);
        Assert.DoesNotContain("\r", first);
        Assert.EndsWith("\n", first);
        Assert.Contains("\"missing\": \"kept\"", first);
    }

    [Fact]
    public void Serialize_NonNullableOmittedWhenNull()
    {
        var json = CanonicalJson.Serialize(new Sample("x", 0, [], null));

        Assert.DoesNotContain("missing", json);
    }

    [Fact]
    public void Deserialize_RoundTripsTheSameText()
    {
        var original = new Sample("round", 7, ["a", "b"], "source");
        var text = CanonicalJson.Serialize(original);

        var parsed = CanonicalJson.Deserialize<Sample>(text);

        Assert.NotNull(parsed);
        Assert.Equal(original.Name, parsed!.Name);
        Assert.Equal(original.Count, parsed.Count);
        Assert.Equal(original.Ordered, parsed.Ordered);
        Assert.Equal(original.Missing, parsed.Missing);
        Assert.Equal(text, CanonicalJson.Serialize(parsed));
    }

    [Fact]
    public void Serialize_NonAsciiContentStaysReadable()
    {
        var json = CanonicalJson.Serialize(new Sample("memori: café ✓", 1, [], null));

        Assert.Contains("café ✓", json);
        Assert.Equal(json, Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(json)));
    }
}
