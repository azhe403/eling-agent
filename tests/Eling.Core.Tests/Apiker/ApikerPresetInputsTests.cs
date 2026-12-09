using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerPresetInputsTests
{
    private const string Inputs = """
    { "path": { "id": "7" }, "query": { "page": "2", "off": "x" }, "queryOff": { "off": true },
      "extra": "a=1&b=2", "body": "{\"b\":1}" }
    """;

    [Fact]
    public void Merge_FillsQueryFromPreset_ExtraPairs_SkipsQueryOffNames()
    {
        var merged = ApikerPresetInputs.Merge(Inputs, null, null, null);

        Assert.Equal(new Dictionary<string, string> { ["page"] = "2", ["a"] = "1", ["b"] = "2" }, merged.Query);
    }

    [Fact]
    public void Merge_PresetPathBecomesVariable()
    {
        var merged = ApikerPresetInputs.Merge(Inputs, null, null, null);

        Assert.Equal(new Dictionary<string, string> { ["id"] = "7" }, merged.Variables);
    }

    [Fact]
    public void Merge_ExplicitArgumentsWinFieldByField()
    {
        var merged = ApikerPresetInputs.Merge(Inputs,
            new Dictionary<string, string> { ["page"] = "9", ["off"] = "yes" },
            new Dictionary<string, string> { ["id"] = "8" },
            "{\"b\":2}");

        Assert.Equal("9", merged.Query["page"]);
        Assert.Equal("yes", merged.Query["off"]);
        Assert.Equal("8", merged.Variables["id"]);
        Assert.Equal("{\"b\":2}", merged.Body);
    }

    [Fact]
    public void Merge_EmptyPresetBody_KeepsStoredBody()
    {
        var merged = ApikerPresetInputs.Merge("""{ "body": "" }""", null, null, null);

        Assert.Null(merged.Body);
    }

    [Fact]
    public void Merge_InvalidJson_Throws()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => ApikerPresetInputs.Merge("not json", null, null, null));
    }
}
