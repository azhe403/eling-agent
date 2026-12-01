using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerOpenApiImporterTests
{
    private const string Spec = """
    {
      "openapi": "3.0.0",
      "info": { "title": "Demo", "version": "1.2" },
      "paths": {
        "/users": {
          "get": { "operationId": "listUsers", "summary": "List" },
          "post": { "operationId": "createUser", "requestBody": { "content": { "application/json": { "example": {"a":1} } } } }
        },
        "/users/{id}": { "get": { "summary": "Get one" } }
      }
    }
    """;

    [Fact]
    public void Import_ThreeOperations_ProducesThreeRequests()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        Assert.Equal("Demo", result.Title);
        Assert.Equal("1.2", result.Version);
        Assert.Equal(3, result.Requests.Count);
        Assert.Contains(result.Requests, r => r.Name == "listUsers" && r.Step.Method == "GET");
        Assert.Contains(result.Requests, r => r.Name == "createUser" && r.Step.Method == "POST");
    }

    [Fact]
    public void Name_FromOperationId_FallsBackToMethodAndPath()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        Assert.Contains(result.Requests, r => r.Name == "GET /users/{id}");
    }

    [Fact]
    public void PathParameter_StaysAsPlaceholder()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        Assert.Equal("/users/{id}", Assert.Single(result.Requests, r => r.Name == "GET /users/{id}").Step.PathOrUrl);
    }

    [Fact]
    public void QueryParameter_BecomesVariablePlaceholder()
    {
        const string spec = """
        { "openapi": "3.0.0", "paths": { "/items": { "get": { "operationId": "items", "parameters": [
          { "name": "q", "in": "query" }, { "name": "page", "in": "path" }
        ] } } } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal("/items?q={{q}}", Assert.Single(result.Requests).Step.PathOrUrl);
    }

    [Fact]
    public void ExampleBody_SeedsStepBody()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        Assert.Equal("{\"a\":1}", Assert.Single(result.Requests, r => r.Name == "createUser").Step.Body);
    }

    [Fact]
    public void SwaggerDocument_ThrowsUnsupportedVersion()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ApikerOpenApiImporter.Import("{\"swagger\":\"2.0\"}"));

        Assert.Contains("unsupported_version", ex.Message);
    }

    [Fact]
    public void MissingOpenApi_ThrowsNotOpenapiDocument()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ApikerOpenApiImporter.Import("{}"));

        Assert.Contains("not_openapi_document", ex.Message);
    }

    [Fact]
    public void OverFourMegabytes_ThrowsSpecTooLarge()
    {
        var spec = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"" + new string('x', 4 * 1024 * 1024) + "\"}}";

        var ex = Assert.Throws<InvalidOperationException>(() => ApikerOpenApiImporter.Import(spec));

        Assert.Contains("spec_too_large", ex.Message);
    }

    [Theory]
    [InlineData("""["Orders","Extra"]""", "Orders")]
    [InlineData("""["Billing/Invoice"]""", "Billing/Invoice")]
    [InlineData("""[" /Billing// Invoice / "]""", "Billing/Invoice")]
    [InlineData("""["  "]""", null)]
    [InlineData("[]", null)]
    public void Folder_ComesFromFirstTag(string tags, string? expected)
    {
        var spec = $$"""{ "openapi":"3.0.0", "paths": { "/a": { "get": { "tags": {{tags}} } } } }""";

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal(expected, Assert.Single(result.Requests).Folder);
    }

    [Fact]
    public void Requests_FollowDeclaredTagOrder_ThenDocumentOrder()
    {
        const string spec = """
        { "openapi":"3.0.0", "tags": [ { "name":"Second" }, { "name":"First" } ], "paths": {
          "/untagged": { "get": {} },
          "/f1": { "get": { "tags":["First"] } },
          "/s1": { "get": { "tags":["Second"] } },
          "/f2": { "get": { "tags":["First"] } }
        } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal(
            ["/s1", "/f1", "/f2", "/untagged"],
            result.Requests.Select(r => r.Step.PathOrUrl));
    }

    [Fact]
    public void DuplicateOperationId_SuffixedWithMinusTwo()
    {
        const string spec = """
        { "openapi":"3.0.0", "paths": {
          "/a": { "get": { "operationId":"same" } },
          "/b": { "get": { "operationId":"same" } }
        } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Contains(result.Requests, r => r.Name == "same");
        Assert.Contains(result.Requests, r => r.Name == "same-2");
    }
}
