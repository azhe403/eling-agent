using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

/// <summary>
/// The manual-request rules: a known method and a rooted path or absolute
/// http(s) URL, shared by the endpoint and the clients.
/// </summary>
public class ApikerManualRequestRulesTests
{
    [Theory]
    [InlineData("GET")]
    [InlineData("post")]
    [InlineData(" Patch ")]
    [InlineData("OPTIONS")]
    public void IsSupportedMethod_AcceptsTheKnownMethods(string method)
    {
        Assert.True(ApikerManualRequestRules.IsSupportedMethod(method));
    }

    [Theory]
    [InlineData("")]
    [InlineData("TRACE")]
    [InlineData("GET /x")]
    [InlineData(null)]
    public void IsSupportedMethod_RefusesTheRest(string? method)
    {
        Assert.False(ApikerManualRequestRules.IsSupportedMethod(method));
    }

    [Theory]
    [InlineData("/v1/ping")]
    [InlineData("  /v1/ping  ")]
    [InlineData("https://api.example.com/v1/ping")]
    [InlineData("http://localhost:5000/x")]
    public void ValidatePath_AcceptsARootedPathOrAnHttpUrl(string path)
    {
        Assert.Null(ApikerManualRequestRules.ValidatePath(path));
    }

    [Fact]
    public void ValidatePath_RequiresAPath()
    {
        Assert.Equal("path is required", ApikerManualRequestRules.ValidatePath("   "));
        Assert.Equal("path is required", ApikerManualRequestRules.ValidatePath(null));
    }

    [Fact]
    public void ValidatePath_RefusesARelativePath()
    {
        Assert.Contains("must start with /", ApikerManualRequestRules.ValidatePath("v1/ping"));
    }

    [Fact]
    public void ValidatePath_RefusesANonHttpAbsoluteUrl()
    {
        Assert.Contains("http or https", ApikerManualRequestRules.ValidatePath("ftp://example.com/x"));
    }
}
