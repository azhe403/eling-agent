using System;
using System.Text.Json;
using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

/// <summary>
/// The mutation guard: only GET, HEAD and OPTIONS pass a guarded environment,
/// and an environment without the flag behaves exactly as before.
/// </summary>
public class ApikerMutationGuardTests
{
    private static readonly JsonSerializerOptions CaseInsensitive = new() { PropertyNameCaseInsensitive = true };

    private static ApikerEnvironment Environment(bool blocksMutations, string name = "Production") => new(
        "env-1",
        "mod-1",
        name,
        "https://api.example.com",
        [],
        true,
        DateTimeOffset.UtcNow,
        DateTimeOffset.UtcNow,
        blocksMutations);

    [Theory]
    [InlineData("GET")]
    [InlineData("get")]
    [InlineData(" HEAD ")]
    [InlineData("OPTIONS")]
    public void IsMutation_AllowsTheSafeMethods(string method)
    {
        Assert.False(ApikerMutationGuard.IsMutation(method));
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("put")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    [InlineData("")]
    [InlineData(null)]
    public void IsMutation_BlocksEverythingElse(string? method)
    {
        Assert.True(ApikerMutationGuard.IsMutation(method));
    }

    [Fact]
    public void BlockedReason_NamesTheEnvironmentAndTheMethod()
    {
        var reason = ApikerMutationGuard.BlockedReason(Environment(true), "post");

        Assert.NotNull(reason);
        Assert.Contains("Production", reason);
        Assert.Contains("POST", reason);
        Assert.Contains("mutation guard", reason);
    }

    [Fact]
    public void BlockedReason_IsNullForSafeMethods_EvenWhenFlagged()
    {
        Assert.Null(ApikerMutationGuard.BlockedReason(Environment(true), "GET"));
        Assert.Null(ApikerMutationGuard.BlockedReason(Environment(true), "HEAD"));
        Assert.Null(ApikerMutationGuard.BlockedReason(Environment(true), "OPTIONS"));
    }

    [Fact]
    public void BlockedReason_IsNullWithoutTheFlag()
    {
        Assert.Null(ApikerMutationGuard.BlockedReason(Environment(false), "POST"));
        Assert.Null(ApikerMutationGuard.BlockedReason(null, "POST"));
    }

    [Fact]
    public void TheFlagDefaultsToOff_AndOldJsonStillReads()
    {
        var environment = new ApikerEnvironment(
            "env-1", "mod-1", "Dev", "http://localhost:5000", [], true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        Assert.False(environment.BlocksMutations);

        const string oldJson = """
            {"id":"env-1","moduleId":"mod-1","name":"Dev","baseUrl":"http://localhost:5000","headers":[],
             "isDefault":true,"createdAt":"2026-12-16T05:00:00+00:00","updatedAt":"2026-12-16T05:00:00+00:00"}
            """;
        var read = JsonSerializer.Deserialize<ApikerEnvironment>(oldJson, CaseInsensitive);

        Assert.NotNull(read);
        Assert.False(read.BlocksMutations);
        Assert.Equal("Dev", read.Name);
    }

    [Fact]
    public void TheFlagSurvivesARoundTrip()
    {
        var flagged = Environment(true) with { BlocksMutations = true };

        var json = JsonSerializer.Serialize(flagged);
        var back = JsonSerializer.Deserialize<ApikerEnvironment>(json, CaseInsensitive);

        Assert.NotNull(back);
        Assert.True(back.BlocksMutations);
        Assert.Equal("Production", back.Name);
    }
}
