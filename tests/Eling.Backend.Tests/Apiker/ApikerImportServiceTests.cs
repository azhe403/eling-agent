using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerImportServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikerimport-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-12-01T00:00:00Z");

    private JsonApikerStore Store
    {
        get
        {
            Directory.CreateDirectory(_root);
            return new JsonApikerStore(new UserScope(_root), NullLogger<JsonApikerStore>.Instance);
        }
    }

    private const string SpecJson = """
        {
          "openapi": "3.0.3",
          "info": { "title": "Verify API", "version": "1.0.0" },
          "servers": [{ "url": "https://api.example.com/v1" }],
          "paths": {
            "/ping": {
              "get": {
                "operationId": "verifyPing",
                "responses": { "200": { "description": "ok" } }
              }
            }
          }
        }
        """;

    private void AddModule()
    {
        Store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Verify module", null, null, 0, Stamp, Stamp)],
        });
    }

    private static ApikerSpecSource Spec(string id) => new(
        id, "m1", "file", null, "openapi.json", "payload",
        "Verify API", "1.0.0", 0, false, null, null, null, null, null,
        Stamp, Stamp);

    [Fact]
    public void ApplyFromFile_SpecNotInStore_AddsSpecAndGeneratedRequests()
    {
        AddModule();
        var store = Store;

        var applied = ApikerImportService.ApplyFromFile(Spec("spec-new"), SpecJson, store);

        Assert.Equal("spec-new", applied.Id);
        Assert.Equal(1, applied.OperationCount);
        var snapshot = store.GetSnapshot();
        Assert.Single(snapshot.SpecSources);
        var request = Assert.Single(snapshot.Requests);
        Assert.Equal("verifyPing", request.Name);
        Assert.Equal("spec-new", request.SpecSourceId);
        var step = Assert.IsType<ApikerHttpStep>(Assert.Single(request.Steps));
        Assert.Equal("GET", step.Method);
        Assert.Equal("/ping", step.PathOrUrl);
    }

    [Fact]
    public void ApplyFromFile_ExistingSpec_RefreshesInPlace()
    {
        AddModule();
        var store = Store;
        store.Update(current => current with
        {
            SpecSources = [Spec("spec-old")],
        });

        ApikerImportService.ApplyFromFile(Spec("spec-old") with { Title = "old title" }, SpecJson, store);

        var snapshot = store.GetSnapshot();
        Assert.Single(snapshot.SpecSources);
        Assert.Equal("Verify API", Assert.Single(snapshot.SpecSources).Title);
        Assert.Single(snapshot.Requests);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
