using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerCurlBuilderTests
{
    [Fact]
    public void Build_RendersMethodUrlHeadersAndBody()
    {
        var request = new ApikerResolvedRequest(
            "https://api.example.com/v1/items?q=a&page=2",
            "POST",
            [new ApikerHeader("Accept", "application/json"), new ApikerHeader("Content-Type", "application/json")],
            "{\"a\":1}");

        var curl = ApikerCurlBuilder.Build(request);

        Assert.StartsWith("curl -X POST 'https://api.example.com/v1/items?q=a&page=2'", curl);
        Assert.Contains("-H 'Accept: application/json'", curl);
        Assert.Contains("--data-raw '{\"a\":1}'", curl);
    }

    [Fact]
    public void Build_ShowsHeaderValuesInFull_SoTheCurlIsUsable()
    {
        var request = new ApikerResolvedRequest(
            "https://x/y",
            "GET",
            [
                new ApikerHeader("Authorization", "Bearer SUPERSECRET"),
                new ApikerHeader("X-Api-Key", "abc123"),
                new ApikerHeader("X-Trace-Id", "t1"),
            ],
            null);

        var curl = ApikerCurlBuilder.Build(request);

        Assert.Contains("-H 'Authorization: Bearer SUPERSECRET'", curl);
        Assert.Contains("-H 'X-Api-Key: abc123'", curl);
        Assert.Contains("-H 'X-Trace-Id: t1'", curl);
    }

    [Fact]
    public void Build_EscapesSingleQuotes()
    {
        var request = new ApikerResolvedRequest("https://x/y", "POST", [], "it's");

        var curl = ApikerCurlBuilder.Build(request);

        Assert.Contains("--data-raw 'it'\\''s'", curl);
    }

    [Fact]
    public void Build_LeavesOutAnEmptyBody()
    {
        var request = new ApikerResolvedRequest("https://x/y", "GET", [], null);

        Assert.DoesNotContain("--data-raw", ApikerCurlBuilder.Build(request));
    }

    [Fact]
    public void Build_UrlEncodedFields_RenderOneDataFlag()
    {
        var request = new ApikerResolvedRequest("https://x/y", "POST", [], null, ApikerBodyType.UrlEncoded,
            [new ApikerFormField("a", "1"), new ApikerFormField("b", "two words"), new ApikerFormField("off", "x", Enabled: false)]);

        var curl = ApikerCurlBuilder.Build(request);

        Assert.Contains("-d 'a=1&b=two+words'", curl);
        Assert.DoesNotContain("off", curl);
    }

    [Fact]
    public void Build_MultipartFields_RenderFormFlags()
    {
        var request = new ApikerResolvedRequest("https://x/y", "POST", [], null, ApikerBodyType.Multipart,
            [new ApikerFormField("a", "1"), new ApikerFormField("f", "C:/tmp/x.txt", IsFile: true)]);

        var curl = ApikerCurlBuilder.Build(request);

        Assert.Contains("-F 'a=1'", curl);
        Assert.Contains("-F 'f=@C:/tmp/x.txt'", curl);
        Assert.DoesNotContain("--data-raw", curl);
    }
}
