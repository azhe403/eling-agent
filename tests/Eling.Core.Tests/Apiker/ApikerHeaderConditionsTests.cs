using System.Text.Json;
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerHeaderConditionsTests
{
    private static ApikerHeader Header(
        string[]? only = null,
        string[]? except = null,
        string[]? onlyContains = null,
        string[]? exceptContains = null) =>
        new("X-Test", "v", true,
            [.. (only ?? []).Select(name => new ApikerEnvironmentMatch(name)),
             .. (onlyContains ?? []).Select(name => new ApikerEnvironmentMatch(name, Contains: true))],
            [.. (except ?? []).Select(name => new ApikerEnvironmentMatch(name)),
             .. (exceptContains ?? []).Select(name => new ApikerEnvironmentMatch(name, Contains: true))]);

    [Fact]
    public void AnUnconditionalHeaderAppliesEverywhere_IncludingNoEnvironment()
    {
        Assert.True(ApikerHeaderConditions.Applies(Header(), "Staging"));
        Assert.True(ApikerHeaderConditions.Applies(Header(), null));
    }

    [Fact]
    public void OnlyIn_AppliesToTheNamedEnvironment_CaseInsensitively()
    {
        var header = Header(only: ["Staging"]);

        Assert.True(ApikerHeaderConditions.Applies(header, "staging"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Development"));
        // Nothing active: no name matches, so a restricted header is left out.
        Assert.False(ApikerHeaderConditions.Applies(header, null));
    }

    [Fact]
    public void SeveralIncludes_AnyMatchApplies()
    {
        var header = Header(only: ["Local", "Internal"]);

        Assert.True(ApikerHeaderConditions.Applies(header, "Local"));
        Assert.True(ApikerHeaderConditions.Applies(header, "internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Dev"));
        Assert.False(ApikerHeaderConditions.Applies(header, null));
    }

    [Fact]
    public void SeveralExcludes_AnyMatchWins()
    {
        var header = Header(only: ["Local", "Internal"], except: ["Internal", "Staging"]);

        Assert.False(ApikerHeaderConditions.Applies(header, "Internal"));
        Assert.False(ApikerHeaderConditions.Applies(header, "Staging"));
        Assert.True(ApikerHeaderConditions.Applies(header, "Local"));
        // An exclusion alone applies everywhere except its names.
        Assert.True(ApikerHeaderConditions.Applies(Header(except: ["Dev", "Staging"]), "Local"));
        Assert.False(ApikerHeaderConditions.Applies(Header(except: ["Dev", "Staging"]), "Dev"));
    }

    [Fact]
    public void Contains_MatchesAVariantName_ForIncludeAndExclude()
    {
        var include = Header(onlyContains: ["Internal"]);
        Assert.True(ApikerHeaderConditions.Applies(include, "develop Internal"));
        Assert.True(ApikerHeaderConditions.Applies(include, "STAGING internal"));
        Assert.False(ApikerHeaderConditions.Applies(include, "Local"));

        var exclude = Header(exceptContains: ["Internal"]);
        Assert.False(ApikerHeaderConditions.Applies(exclude, "develop Internal"));
        Assert.True(ApikerHeaderConditions.Applies(exclude, "Local"));
    }

    [Fact]
    public void Exact_IsTheDefault_AndDoesNotMatchASubstring()
    {
        var header = Header(only: ["Internal"]);

        Assert.False(ApikerHeaderConditions.Applies(header, "develop Internal"));
        Assert.True(ApikerHeaderConditions.Applies(header, "Internal"));
    }

    [Fact]
    public void ExclusionWins_EvenWhenItIsTheContainsEntry()
    {
        var header = Header(onlyContains: ["Internal"], exceptContains: ["Staging"]);

        Assert.False(ApikerHeaderConditions.Applies(header, "Staging Internal"));
        Assert.True(ApikerHeaderConditions.Applies(header, "develop Internal"));
    }

    [Fact]
    public void ABlankNameNeverMatches()
    {
        Assert.False(ApikerHeaderConditions.Applies(Header(onlyContains: ["  "]), "anything"));
    }

    [Fact]
    public void SkipReason_NamesTheCondition()
    {
        Assert.Null(ApikerHeaderConditions.SkipReason(Header(), "Dev"));
        Assert.Contains("excluded in Dev", ApikerHeaderConditions.SkipReason(Header(except: ["Dev"]), "Dev"));
        Assert.Contains("not Staging", ApikerHeaderConditions.SkipReason(Header(only: ["Prod"]), "Staging"));
        Assert.Contains("no environment", ApikerHeaderConditions.SkipReason(Header(only: ["Prod"]), null));
        Assert.Contains("(contains)", ApikerHeaderConditions.SkipReason(Header(onlyContains: ["Internal"]), "Local"));
    }

    [Fact]
    public void AHeaderWrittenBeforeLists_SingleString_StillLoadsAsExact()
    {
        const string json = """
        {
          "Modules": [{
            "Id": "m1", "Name": "M", "ParentId": null, "Description": null, "SortOrder": 0,
            "CreatedAt": "2026-01-01T00:00:00+00:00", "UpdatedAt": "2026-01-01T00:00:00+00:00",
            "Headers": [{ "Name": "X-A", "Value": "1", "Enabled": true, "OnlyInEnvironments": "Staging" }]
          }],
          "Requests": [], "Environments": [], "SpecSources": [], "ScratchEntries": []
        }
        """;

        var snapshot = JsonSerializer.Deserialize(json, ApikerJsonContext.Default.ApikerSnapshot)!;

        var header = Assert.Single(snapshot.Modules[0].Headers!);
        Assert.Equal(new ApikerEnvironmentMatch("Staging"), Assert.Single(header.OnlyInEnvironments!));
        Assert.True(ApikerHeaderConditions.Applies(header, "Staging"));
        Assert.False(ApikerHeaderConditions.Applies(header, "develop Staging"));
    }

    [Fact]
    public void AnArrayOfPlainNames_LoadsAsExactMatches()
    {
        const string json = """
        {
          "Modules": [{
            "Id": "m1", "Name": "M", "ParentId": null, "Description": null, "SortOrder": 0,
            "CreatedAt": "2026-01-01T00:00:00+00:00", "UpdatedAt": "2026-01-01T00:00:00+00:00",
            "Headers": [{ "Name": "X-A", "Value": "1", "OnlyInEnvironments": ["Local", "Internal"] }]
          }],
          "Requests": [], "Environments": [], "SpecSources": [], "ScratchEntries": []
        }
        """;

        var snapshot = JsonSerializer.Deserialize(json, ApikerJsonContext.Default.ApikerSnapshot)!;

        var header = Assert.Single(snapshot.Modules[0].Headers!);
        Assert.Equal(
            [new ApikerEnvironmentMatch("Local"), new ApikerEnvironmentMatch("Internal")],
            header.OnlyInEnvironments);
    }

    [Fact]
    public void WritesConditionsAsObjects()
    {
        var module = new ApikerModule("m1", "M", null, null, 0, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow,
            [Header(only: ["Local"], onlyContains: ["Internal"])]);

        var json = JsonSerializer.Serialize(module, ApikerJsonContext.Default.ApikerModule);

        Assert.Contains("\"OnlyInEnvironments\": [", json, StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Local\"", json, StringComparison.Ordinal);
        Assert.Contains("\"contains\": true", json, StringComparison.Ordinal);
    }
}
