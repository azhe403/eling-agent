using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerRequestNameTests
{
    [Theory]
    [InlineData("GET /api/memories", "/api/memories")]
    [InlineData("POST /orders/{id}", "/orders/{id}")]
    [InlineData("PUT ping", "ping")]
    [InlineData("PATCH /users", "/users")]
    [InlineData("DELETE /users/1", "/users/1")]
    [InlineData("HEAD /health", "/health")]
    [InlineData("OPTIONS /cors", "/cors")]
    public void LeadingMethod_IsStripped(string name, string expected)
    {
        Assert.Equal(expected, ApikerRequestName.StripMethodPrefix(name));
    }

    [Theory]
    [InlineData("Get List Users")]
    [InlineData("get /users")]
    [InlineData("GETTING /users")]
    [InlineData("GET")]
    [InlineData("/api/memories")]
    [InlineData("")]
    public void OrdinaryName_IsKept(string name)
    {
        Assert.Equal(name, ApikerRequestName.StripMethodPrefix(name));
    }

    [Fact]
    public void Stripping_IsIdempotent()
    {
        var once = ApikerRequestName.StripMethodPrefix("GET /api");
        Assert.Equal("/api", ApikerRequestName.StripMethodPrefix(once));
    }
}
