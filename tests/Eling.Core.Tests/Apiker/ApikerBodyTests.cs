using System.Text.Json;
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerBodyTests
{
    [Fact]
    public void AnOldSnapshotWithoutFormData_LoadsWithNulls()
    {
        const string json = """
        {
          "Modules": [],
          "Requests": [{
            "Id": "r1", "ModuleId": "m1", "Name": "Old", "Source": "manual",
            "SpecSourceId": null, "OperationId": null,
            "CreatedAt": "2026-01-01T00:00:00+00:00", "UpdatedAt": "2026-01-01T00:00:00+00:00",
            "Steps": [{ "Kind": "http", "Method": "POST", "PathOrUrl": "/x", "Headers": [], "Body": "{\"a\":1}" }]
          }],
          "Environments": [], "SpecSources": [], "ScratchEntries": []
        }
        """;

        var snapshot = JsonSerializer.Deserialize(json, ApikerJsonContext.Default.ApikerSnapshot)!;

        var step = Assert.Single(Assert.Single(snapshot.Requests).Steps);
        Assert.Null(step.BodyType);
        Assert.Null(step.FormFields);
        Assert.Equal("{\"a\":1}", step.Body);
    }

    [Fact]
    public void ARoundTrip_KeepsTheBodyTypeAndFields()
    {
        var now = DateTimeOffset.UtcNow;
        var fields = new List<ApikerFormField>
        {
            new("title", "hello"),
            new("upload", "C:/tmp/a.txt", IsFile: true),
            new("off", "x", Enabled: false),
        };
        var request = new ApikerRequest("r1", "m1", "Form",
            [new ApikerHttpStep("http", "POST", "/orders", [], "raw", ApikerBodyType.Multipart, fields)],
            "manual", null, null, now, now);
        var snapshot = new ApikerSnapshot([], [request], [], [], []);

        var json = JsonSerializer.Serialize(snapshot, ApikerJsonContext.Default.ApikerSnapshot);
        Assert.Contains("\"BodyType\": \"multipart\"", json, StringComparison.Ordinal);

        var back = JsonSerializer.Deserialize(json, ApikerJsonContext.Default.ApikerSnapshot)!;
        var step = Assert.Single(Assert.Single(back.Requests).Steps);
        Assert.Equal(ApikerBodyType.Multipart, step.BodyType);
        Assert.Equal(fields.ToArray(), step.FormFields!.ToArray());
    }

    [Fact]
    public void Sendable_KeepsOnlyEnabledNamedFields()
    {
        var fields = new List<ApikerFormField>
        {
            new("title", "hello"),
            new("off", "x", Enabled: false),
            new("   ", "blank name"),
            new("", "empty name"),
        };

        Assert.Equal(["title"], ApikerFormField.Sendable(fields).Select(f => f.Name));
        Assert.Empty(ApikerFormField.Sendable(null));
        Assert.Empty(ApikerFormField.Sendable([]));
    }

    [Fact]
    public void WireNames_RoundTrip_AndUnknownIsNull()
    {
        foreach (var type in Enum.GetValues<ApikerBodyType>())
            Assert.Equal(type, ApikerBodyTypes.Parse(ApikerBodyTypes.Name(type)));

        Assert.Equal(ApikerBodyType.UrlEncoded, ApikerBodyTypes.Parse(" URLENCODED "));
        Assert.Null(ApikerBodyTypes.Parse("nonsense"));
        Assert.Null(ApikerBodyTypes.Parse(null));
    }
}
