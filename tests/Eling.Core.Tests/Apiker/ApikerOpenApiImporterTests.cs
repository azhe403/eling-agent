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
    public void Name_WithoutOperationId_IsTheSummaryElseThePath()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        // /users/{id} has no operationId; its summary names it.
        Assert.Contains(result.Requests, r => r.Name == "Get one" && r.Step.Method == "GET");
    }

    [Fact]
    public void Name_WithoutOperationIdOrSummary_IsThePath_AndNeverTheMethod()
    {
        const string spec = """
        { "openapi":"3.0.0", "paths": {
          "/users": { "get": {}, "post": {} },
          "/health": { "get": {} }
        } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        // The method is a separate badge, so it is not part of the name, and a
        // GET and a POST on one path may share the name: the badge tells them apart.
        Assert.Equal(["/users", "/users", "/health"], result.Requests.Select(r => r.Name));
        Assert.Equal(["GET", "POST", "GET"], result.Requests.Select(r => r.Step.Method));
        Assert.All(result.Requests, r => Assert.DoesNotContain(" ", r.Name));
    }

    [Fact]
    public void Name_SameNameAndMethod_SuffixedWithMinusTwo()
    {
        const string spec = """
        { "openapi":"3.0.0", "paths": {
          "/a": { "get": { "summary":"List" } },
          "/b": { "get": { "summary":"List" } },
          "/c": { "post": { "summary":"List" } }
        } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        // The same method cannot share a name; another method can.
        Assert.Equal(["List", "List-2", "List"], result.Requests.Select(r => r.Name));
    }

    [Fact]
    public void PathParameter_StaysAsPlaceholder()
    {
        var result = ApikerOpenApiImporter.Import(Spec);

        Assert.Equal("/users/{id}", Assert.Single(result.Requests, r => r.Name == "Get one").Step.PathOrUrl);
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

    private const string Swagger20 = """
    {
      "swagger": "2.0",
      "info": { "title": "Legacy", "version": "1.0" },
      "host": "api.example.com",
      "basePath": "/v1",
      "schemes": ["https"],
      "tags": [{ "name": "Orders" }],
      "paths": {
        "/orders": {
          "parameters": [{ "name": "tenant", "in": "query" }],
          "get": { "operationId": "listOrders", "tags": ["Orders"], "parameters": [{ "name": "page", "in": "query" }] },
          "post": { "operationId": "createOrder", "tags": ["Orders"], "parameters": [
            { "name": "body", "in": "body", "schema": { "example": { "a": 1 } } }
          ] }
        }
      }
    }
    """;

    [Fact]
    public void Swagger20_ProjectsOperations()
    {
        var result = ApikerOpenApiImporter.Import(Swagger20);

        Assert.Equal("Legacy", result.Title);
        Assert.Equal(2, result.Requests.Count);
        Assert.All(result.Requests, r => Assert.Equal("Orders", r.Folder));
    }

    [Fact]
    public void Swagger20_PathAndOperationQueryParameters_BecomePlaceholders()
    {
        var result = ApikerOpenApiImporter.Import(Swagger20);

        Assert.Equal("/orders?tenant={{tenant}}&page={{page}}",
            Assert.Single(result.Requests, r => r.Name == "listOrders").Step.PathOrUrl);
    }

    [Fact]
    public void Swagger20_BodyParameterExample_SeedsStepBody()
    {
        var result = ApikerOpenApiImporter.Import(Swagger20);

        Assert.Equal("{\"a\":1}", Assert.Single(result.Requests, r => r.Name == "createOrder").Step.Body);
    }

    [Fact]
    public void Swagger20_XExample_WinsOverSchemaExample()
    {
        const string spec = """
        { "swagger": "2.0", "paths": { "/x": { "post": { "parameters": [
          { "name": "body", "in": "body", "x-example": "{\"b\":2}", "schema": { "example": { "a": 1 } } }
        ] } } } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal("{\"b\":2}", Assert.Single(result.Requests).Step.Body);
    }

    [Fact]
    public void Swagger12Document_ThrowsUnsupportedVersion()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ApikerOpenApiImporter.Import("{\"swagger\":\"1.2\"}"));

        Assert.Contains("unsupported_version", ex.Message);
        Assert.Contains("1.2", ex.Message);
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
    [InlineData("""["  "]""", "default")]
    [InlineData("[]", "default")]
    public void Folder_ComesFromFirstTag(string tags, string? expected)
    {
        var spec = $$"""{ "openapi":"3.0.0", "paths": { "/a": { "get": { "tags": {{tags}} } } } }""";

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal(expected, Assert.Single(result.Requests).Folder);
    }

    [Fact]
    public void Import_GroupsOperationsUnderTheirFirstTag()
    {
        const string spec = """
        { "openapi":"3.0.0", "tags": [ { "name":"Orders" }, { "name":"Billing" } ], "paths": {
          "/orders": { "get": { "operationId":"listOrders", "tags":["Orders"] } },
          "/orders/{id}": { "put": { "operationId":"updateOrder", "tags":["Orders","Extra"] } },
          "/invoices": { "get": { "operationId":"listInvoices", "tags":["Billing/Invoice"] } },
          "/misc": { "get": { "operationId":"misc" } }
        } }
        """;

        var result = ApikerOpenApiImporter.Import(spec);

        Assert.Equal("Orders", result.Requests.Single(r => r.Name == "listOrders").Folder);
        // The first tag wins when an operation carries several.
        Assert.Equal("Orders", result.Requests.Single(r => r.Name == "updateOrder").Folder);
        Assert.Equal("Billing/Invoice", result.Requests.Single(r => r.Name == "listInvoices").Folder);
        Assert.Equal("default", result.Requests.Single(r => r.Name == "misc").Folder);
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
