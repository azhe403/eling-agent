using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerSourceNameTests
{
    private static ApikerSpecSource Source(
        string id,
        string? title = null,
        string? version = null,
        string? url = null,
        string? originalFileName = null,
        string? nameOverride = null) =>
        new(id, "m1", url is null ? "file" : "url", url, originalFileName, "payload.json", title, version,
            0, false, null, null, null, null, null,
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, NameOverride: nameOverride);

    [Fact]
    public void Override_Wins_AndIsTrimmed()
    {
        Assert.Equal("My API",
            ApikerSourceName.Effective(Source("s1", title: "IBL", version: "v1", nameOverride: "  My API  ")));
    }

    [Fact]
    public void NoOverride_UsesTitleAndVersion()
    {
        Assert.Equal("IBL | v2", ApikerSourceName.Effective(Source("s1", title: "IBL", version: "v2")));
    }

    [Fact]
    public void TitleWithoutVersion_IsTheTitle()
    {
        Assert.Equal("IBL", ApikerSourceName.Effective(Source("s1", title: "IBL")));
    }

    [Fact]
    public void NoTitle_FallsBackToTheUrl()
    {
        Assert.Equal("https://x/openapi.json",
            ApikerSourceName.Effective(Source("s1", url: "https://x/openapi.json", originalFileName: "openapi.json")));
    }

    [Fact]
    public void NoTitleOrUrl_UsesTheFileName()
    {
        Assert.Equal("openapi.json", ApikerSourceName.Effective(Source("s1", originalFileName: "openapi.json")));
    }

    [Fact]
    public void Nothing_UsesTheId()
    {
        Assert.Equal("s1", ApikerSourceName.Effective(Source("s1")));
    }

    [Fact]
    public void BlankOverride_FallsBackToTheGeneratedName()
    {
        Assert.Equal("IBL", ApikerSourceName.Effective(Source("s1", title: "IBL", nameOverride: "   ")));
    }
}
