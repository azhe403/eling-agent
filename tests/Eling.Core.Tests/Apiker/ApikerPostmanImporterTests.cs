using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerPostmanImporterTests
{
    private const string Collection = """
    {
      "info": {
        "name": "Upload Files",
        "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json"
      },
      "item": [
        { "name": "Health", "request": { "method": "GET", "url": "http://localhost:3010/health" } },
        { "name": "Multipart", "request": { "method": "POST", "url": "http://localhost:3010/upload",
            "body": { "mode": "formdata", "formdata": [{ "key": "file", "type": "file", "src": "a.txt" }] } } },
        { "name": "Users", "item": [
            { "name": "Get user", "request": {
                "method": "GET",
                "header": [
                  { "key": "Accept", "value": "application/json" },
                  { "key": "X-Debug", "value": "1", "disabled": true }
                ],
                "url": {
                  "raw": "http://api.example.com/users/{{id}}?verbose={{v}}",
                  "protocol": "http",
                  "host": ["api", "example", "com"],
                  "path": ["users", "{{id}}"],
                  "query": [{ "key": "verbose", "value": "{{v}}" }]
                }
            } },
            { "name": "Admin", "item": [
                { "name": "Stats", "item": [
                    { "name": "Summary", "request": { "method": "POST", "url": "http://api.example.com/admin/stats",
                        "body": { "mode": "raw", "raw": "{\"a\":1}" } } }
                ] }
            ] }
        ] }
      ]
    }
    """;

    [Fact]
    public void Collection_ProjectsEveryLeaf_WithFolderPaths()
    {
        var result = ApikerPostmanImporter.Import(Collection);

        Assert.Equal("Upload Files", result.Title);
        Assert.Null(result.Version);
        Assert.Equal(4, result.Requests.Count);
        Assert.Null(result.Requests.Single(r => r.Name == "Health").Folder);
        Assert.Equal("Users", result.Requests.Single(r => r.Name == "Get user").Folder);
        Assert.Equal("Users/Admin/Stats", result.Requests.Single(r => r.Name == "Summary").Folder);
    }

    [Fact]
    public void Request_MethodUrlHeadersBody_AreMapped()
    {
        var result = ApikerPostmanImporter.Import(Collection);

        var get = result.Requests.Single(r => r.Name == "Get user");
        Assert.Equal("GET", get.Step.Method);
        Assert.Equal("/users/{{id}}?verbose={{v}}", get.Step.PathOrUrl);
        var header = Assert.Single(get.Step.Headers);
        Assert.Equal("Accept", header.Name);
        Assert.Equal("application/json", header.Value);

        var summary = result.Requests.Single(r => r.Name == "Summary");
        Assert.Equal("POST", summary.Step.Method);
        Assert.Equal("{\"a\":1}", summary.Step.Body);
    }

    [Fact]
    public void DisabledHeader_IsSkipped()
    {
        var result = ApikerPostmanImporter.Import(Collection);

        Assert.DoesNotContain(result.Requests.SelectMany(r => r.Step.Headers), h => h.Name == "X-Debug");
    }

    [Fact]
    public void UrlObject_KeepsOnlyPathAndQuery()
    {
        const string spec = """
        { "info": { "name": "x", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "item": [{ "name": "one", "request": { "method": "GET", "url": {
            "protocol": "https", "host": ["api", "example", "com"], "path": ["v1", "items", "{{id}}"],
            "query": [{ "key": "q", "value": "{{term}}" }, { "key": "off", "value": "1", "disabled": true }] } } }] }
        """;

        var result = ApikerPostmanImporter.Import(spec);

        Assert.Equal("/v1/items/{{id}}?q={{term}}", Assert.Single(result.Requests).Step.PathOrUrl);
    }

    [Fact]
    public void RawUrl_WithHostAndPort_KeepsOnlyPathAndQuery()
    {
        const string spec = """
        { "info": { "name": "x" }, "item": [
          { "name": "one", "request": { "method": "GET", "url": "http://localhost:3010/health?verbose=1" } } ] }
        """;

        var result = ApikerPostmanImporter.Import(spec);

        Assert.Equal("/health?verbose=1", Assert.Single(result.Requests).Step.PathOrUrl);
    }

    [Fact]
    public void LeadingBaseUrlVariable_IsDropped_LaterVariablesStay()
    {
        const string spec = """
        { "info": { "name": "x" }, "item": [
          { "name": "Root", "request": { "method": "GET", "url": "http://dev-x.internal/{{baseUrl}}/" } },
          { "name": "Get", "request": { "method": "GET", "url": "{{baseUrl}}/users/{{id}}?v={{v}}" } } ] }
        """;

        var result = ApikerPostmanImporter.Import(spec);

        Assert.Equal("/", result.Requests.Single(r => r.Name == "Root").Step.PathOrUrl);
        Assert.Equal("/users/{{id}}?v={{v}}", result.Requests.Single(r => r.Name == "Get").Step.PathOrUrl);
    }

    [Fact]
    public void UrlObject_LeadingVariableSegment_IsDropped()
    {
        const string spec = """
        { "info": { "name": "x" }, "item": [
          { "name": "one", "request": { "method": "GET", "url": {
            "host": ["dev-x"], "path": ["{{baseUrl}}", "users"] } } } ] }
        """;

        var result = ApikerPostmanImporter.Import(spec);

        Assert.Equal("/users", Assert.Single(result.Requests).Step.PathOrUrl);
    }

    [Fact]
    public void DuplicateLeafNames_GetSuffixes_AndDistinctOperationIds()
    {
        const string spec = """
        { "info": { "name": "x", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" },
          "item": [
            { "name": "A", "item": [{ "name": "Ping", "request": { "url": "http://a/ping" } }] },
            { "name": "B", "item": [{ "name": "Ping", "request": { "url": "http://b/ping" } }] }
          ] }
        """;

        var result = ApikerPostmanImporter.Import(spec);

        Assert.Equal(["Ping", "Ping-2"], result.Requests.Select(r => r.Name));
        Assert.Equal(["A/Ping", "B/Ping"], result.Requests.Select(r => r.OperationId));
    }

    [Fact]
    public void OperationIds_StayStable_WhenEarlierItemsAreAdded()
    {
        const string before = """
        { "info": { "name": "x" }, "item": [
          { "name": "Orders", "item": [{ "name": "Get", "request": { "url": "http://a/get" } }] } ] }
        """;
        const string after = """
        { "info": { "name": "x" }, "item": [
          { "name": "Users", "item": [{ "name": "Get", "request": { "url": "http://b/get" } }] },
          { "name": "Orders", "item": [{ "name": "Get", "request": { "url": "http://a/get" } }] } ] }
        """;

        var first = Assert.Single(ApikerPostmanImporter.Import(before).Requests).OperationId;
        var again = ApikerPostmanImporter.Import(after).Requests
            .Single(r => r.Folder == "Orders").OperationId;

        Assert.Equal(first, again);
    }

    [Fact]
    public void SameFolderDuplicateNames_StillGetDistinctOperationIds()
    {
        const string spec = """
        { "info": { "name": "x" }, "item": [
          { "name": "A", "item": [
            { "name": "Ping", "request": { "url": "http://a/one" } },
            { "name": "Ping", "request": { "url": "http://a/two" } } ] } ] }
        """;

        var ids = ApikerPostmanImporter.Import(spec).Requests.Select(r => r.OperationId).ToList();

        Assert.Equal(["A/Ping", "A/Ping-2"], ids);
    }

    [Fact]
    public void FormDataBody_LeavesBodyEmpty()
    {
        var result = ApikerPostmanImporter.Import(Collection);

        Assert.Null(result.Requests.Single(r => r.Name == "Multipart").Step.Body);
    }

    [Fact]
    public void MissingItem_ThrowsInvalidSpec()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ApikerPostmanImporter.Import("""{ "info": { "name": "x" } }"""));

        Assert.Contains("invalid_spec", ex.Message);
    }

    [Fact]
    public void EmptyItemArray_ProducesNoRequests()
    {
        const string spec = """
        { "info": { "name": "x", "schema": "https://schema.getpostman.com/json/collection/v2.1.0/collection.json" }, "item": [] }
        """;

        Assert.Empty(ApikerPostmanImporter.Import(spec).Requests);
    }

    [Fact]
    public void OverFourMegabytes_ThrowsSpecTooLarge()
    {
        var spec = "{\"info\":{\"name\":\"" + new string('x', 4 * 1024 * 1024) + "\"},\"item\":[]}";

        var ex = Assert.Throws<InvalidOperationException>(() => ApikerPostmanImporter.Import(spec));

        Assert.Contains("spec_too_large", ex.Message);
    }
}
