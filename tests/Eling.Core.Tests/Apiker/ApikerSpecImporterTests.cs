using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerSpecImporterTests
{
    [Fact]
    public void PostmanDocument_RoutesToPostmanImporter()
    {
        const string spec = """
        { "info": { "name": "Files", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "item": [{ "name": "Health", "request": { "method": "GET", "url": "http://localhost:3010/health" } }] }
        """;

        var result = ApikerSpecImporter.Import(spec);

        Assert.Equal("Files", result.Title);
        Assert.Equal("Health", Assert.Single(result.Requests).Name);
    }

    [Fact]
    public void OpenApiDocument_StillImports()
    {
        var result = ApikerSpecImporter.Import(
            """{ "openapi": "3.0.0", "paths": { "/ping": { "get": { "operationId": "ping" } } } }""");

        Assert.Equal("ping", Assert.Single(result.Requests).Name);
    }

    [Fact]
    public void MalformedJson_ReportsTheOpenApiParseError()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ApikerSpecImporter.Import("not json"));

        Assert.Contains("invalid_spec", ex.Message);
    }
}
