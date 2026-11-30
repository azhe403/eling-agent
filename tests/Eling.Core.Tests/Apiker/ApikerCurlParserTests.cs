using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerCurlParserTests
{
    [Fact]
    public void BareUrl_BecomesGet()
    {
        var result = ApikerCurlParser.Parse("curl https://api.example.com/users");

        Assert.Null(result.Error);
        Assert.Equal("GET", result.Step.Method);
        Assert.Equal("https://api.example.com/users", result.Step.PathOrUrl);
        Assert.Empty(result.Step.Headers);
        Assert.Null(result.Step.Body);
    }

    [Fact]
    public void ExplicitMethod_AndHeader_AndBody()
    {
        var result = ApikerCurlParser.Parse("curl -X POST -H \"Content-Type: application/json\" -d '{\"a\":1}' https://api.example.com/x");

        Assert.Null(result.Error);
        Assert.Equal("POST", result.Step.Method);
        Assert.Equal("application/json", Assert.Single(result.Step.Headers).Value);
        Assert.Equal("{\"a\":1}", result.Step.Body);
    }

    [Fact]
    public void QuotedHeader_WithSpaces_Survives()
    {
        var result = ApikerCurlParser.Parse("curl -H 'X-Note: hello world' https://api.example.com/");

        Assert.Equal("hello world", Assert.Single(result.Step.Headers).Value);
    }

    [Fact]
    public void BackslashContinuation_Joined()
    {
        var result = ApikerCurlParser.Parse("curl -X PUT \\\n  -H 'X-A: b' \\\n  https://api.example.com/p");

        Assert.Null(result.Error);
        Assert.Equal("PUT", result.Step.Method);
        Assert.Equal("b", Assert.Single(result.Step.Headers).Value);
    }

    [Fact]
    public void UnsupportedFlag_ReportedNotExecuted()
    {
        var result = ApikerCurlParser.Parse("curl --compressed https://api.example.com/");

        Assert.Null(result.Error);
        Assert.Contains("--compressed", result.UnsupportedFlags);
        Assert.Equal("https://api.example.com/", result.Step.PathOrUrl);
    }

    [Fact]
    public void EmptyCommand_ReturnsError()
    {
        var result = ApikerCurlParser.Parse("   ");

        Assert.NotNull(result.Error);
    }
}
