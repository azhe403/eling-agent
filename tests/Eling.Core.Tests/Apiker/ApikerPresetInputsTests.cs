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

    [Fact]
    public void Merge_ReadsTheBodyTypeAndFields()
    {
        var merged = ApikerPresetInputs.Merge("""
            { "bodyType": "multipart",
              "formFields": [
                { "name": "a", "value": "1" },
                { "name": "f", "value": "x.txt", "isFile": true, "enabled": false },
                { "name": "  " }
              ] }
            """, null, null, null);

        Assert.Equal(ApikerBodyType.Multipart, merged.BodyType);
        Assert.Equal(
            [new ApikerFormField("a", "1"), new ApikerFormField("f", "x.txt", false, true)],
            merged.FormFields);
    }

    [Fact]
    public void Merge_ExplicitBodyTypeAndFieldsWin()
    {
        var merged = ApikerPresetInputs.Merge(
            """{ "bodyType": "json", "formFields": [{ "name": "a", "value": "1" }] }""",
            null, null, null, ApikerBodyType.UrlEncoded, [new ApikerFormField("b", "2")]);

        Assert.Equal(ApikerBodyType.UrlEncoded, merged.BodyType);
        Assert.Equal([new ApikerFormField("b", "2")], merged.FormFields);
    }

    [Fact]
    public void Merge_NoFormKeys_LeavesThemUnset()
    {
        var merged = ApikerPresetInputs.Merge(Inputs, null, null, null);

        Assert.Null(merged.BodyType);
        Assert.Null(merged.FormFields);
    }
}
