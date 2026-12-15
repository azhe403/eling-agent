using System.Text.Json;
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerHeaderConditionsTests
{
    private static ApikerEnvironmentMatch Match(string name, ApikerMatchMode mode = ApikerMatchMode.Exact) =>
        new(name, mode);

    private static ApikerHeader Header(
        ApikerEnvironmentMatch[]? only = null,
        ApikerEnvironmentMatch[]? except = null) =>
        new("X-Test", "v", true, only, except);

    [Fact]
    public void AnUnconditionalHeaderAppliesEverywhere_IncludingNoEnvironment()
    {
        Assert.True(ApikerHeaderConditions.Applies(Header(), "Staging"));
        Assert.True(ApikerHeaderConditions.Applies(Header(), null));
    }

    [Fact]
    public void Exact_IsTheDefault_AndDoesNotMatchASubstring()
    {
        var header = Header(only: [Match("Internal")]);

        Assert.True(ApikerHeaderConditions.Applies(header, "internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, "develop Internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Staging Internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, null));
    }

    [Fact]
    public void EveryModeMatchesCaseInsensitively()
    {
        Assert.True(ApikerHeaderConditions.Applies(Header(only: [Match("INTERNAL", ApikerMatchMode.Contains)]), "develop internal"));
        Assert.True(ApikerHeaderConditions.Applies(Header(only: [Match("develop", ApikerMatchMode.StartsWith)]), "DEVELOP Internal"));
        Assert.True(ApikerHeaderConditions.Applies(Header(only: [Match("Internal", ApikerMatchMode.EndsWith)]), "develop INTERNAL"));

        Assert.False(ApikerHeaderConditions.Applies(Header(only: [Match("Internal", ApikerMatchMode.StartsWith)]), "develop Internal"));
        Assert.False(ApikerHeaderConditions.Applies(Header(only: [Match("Internal", ApikerMatchMode.EndsWith)]), "Internal Staging"));
    }

    [Fact]
    public void SeveralIncludes_AnyMatchApplies()
    {
        var header = Header(only: [Match("Local"), Match("Internal", ApikerMatchMode.Contains)]);

        Assert.True(ApikerHeaderConditions.Applies(header, "Local"));
        Assert.True(ApikerHeaderConditions.Applies(header, "Staging Internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Dev"));
    }

    [Fact]
    public void ExclusionWins_InEveryMode()
    {
        var header = Header(
            only: [Match("Internal", ApikerMatchMode.Contains)],
            except: [Match("Staging", ApikerMatchMode.StartsWith)]);

        Assert.False(ApikerHeaderConditions.Applies(header, "Staging Internal"));
        Assert.True(ApikerHeaderConditions.Applies(header, "develop Internal"));
    }

    [Fact]
    public void ABlankNameNeverMatches()
    {
        Assert.False(ApikerHeaderConditions.Applies(Header(only: [Match("  ", ApikerMatchMode.Contains)]), "anything"));
    }

    [Fact]
    public void SkipReason_NamesTheMode()
    {
        Assert.Null(ApikerHeaderConditions.SkipReason(Header(), "Dev"));
        Assert.Contains("excluded in Dev",
            ApikerHeaderConditions.SkipReason(Header(except: [Match("Dev")]), "Dev"));
        Assert.Contains("not Staging",
            ApikerHeaderConditions.SkipReason(Header(only: [Match("Prod")]), "Staging"));
        Assert.Contains("no environment",
            ApikerHeaderConditions.SkipReason(Header(only: [Match("Prod")]), null));
        Assert.Contains("(ends with)",
            ApikerHeaderConditions.SkipReason(Header(only: [Match("Internal", ApikerMatchMode.EndsWith)]), "Local"));
    }

    [Fact]
    public void AHeaderWrittenBeforeLists_SingleString_StillLoadsAsExact()
    {
        var header = Load("""{ "Name": "X-A", "Value": "1", "OnlyInEnvironments": "Staging" }""");

        Assert.Equal(new ApikerEnvironmentMatch("Staging"), Assert.Single(header.OnlyInEnvironments!));
        Assert.True(ApikerHeaderConditions.Applies(header, "Staging"));
        Assert.False(ApikerHeaderConditions.Applies(header, "develop Staging"));
    }

    [Fact]
    public void AnArrayOfPlainNames_LoadsAsExactMatches()
    {
        var header = Load("""{ "Name": "X-A", "Value": "1", "OnlyInEnvironments": ["Local", "Internal"] }""");

        Assert.Equal(
            [new ApikerEnvironmentMatch("Local"), new ApikerEnvironmentMatch("Internal")],
            header.OnlyInEnvironments);
    }

    [Fact]
    public void TheOlderContainsBoolean_StillLoadsAsContains()
    {
        var header = Load("""{ "Name": "X-A", "Value": "1", "OnlyInEnvironments": [{ "name": "Internal", "contains": true }] }""");

        Assert.Equal(new ApikerEnvironmentMatch("Internal", ApikerMatchMode.Contains),
            Assert.Single(header.OnlyInEnvironments!));
        Assert.True(ApikerHeaderConditions.Applies(header, "develop Internal"));
    }

    [Fact]
    public void AStoredMode_LoadsAsThatMode()
    {
        var header = Load("""{ "Name": "X-A", "Value": "1", "ExceptInEnvironments": [{ "name": "Internal", "mode": "endsWith" }] }""");

        Assert.Equal(new ApikerEnvironmentMatch("Internal", ApikerMatchMode.EndsWith),
            Assert.Single(header.ExceptInEnvironments!));
        Assert.False(ApikerHeaderConditions.Applies(header, "develop Internal"));
    }

    [Fact]
    public void WritesConditionsAsNameAndMode()
    {
        var module = new ApikerModule("m1", "M", null, null, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [Header(only: [Match("Local"), Match("Internal", ApikerMatchMode.StartsWith)])]);

        var json = JsonSerializer.Serialize(module, ApikerJsonContext.Default.ApikerModule);

        Assert.Contains("\"OnlyInEnvironments\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Local\"", json, StringComparison.Ordinal);
        Assert.Contains("\"mode\": \"startsWith\"", json, StringComparison.Ordinal);
    }

    // One module carrying the header, read through the persisted JSON context.
    private static ApikerHeader Load(string headerJson)
    {
        var json = $$"""
        {
          "Modules": [{
            "Id": "m1", "Name": "M", "ParentId": null, "Description": null, "SortOrder": 0,
            "CreatedAt": "2026-01-01T00:00:00+00:00", "UpdatedAt": "2026-01-01T00:00:00+00:00",
            "Headers": [{{headerJson}}]
          }],
          "Requests": [], "Environments": [], "SpecSources": [], "ScratchEntries": []
        }
        """;
        var snapshot = JsonSerializer.Deserialize(json, ApikerJsonContext.Default.ApikerSnapshot)!;
        return Assert.Single(snapshot.Modules[0].Headers!);
    }
}
