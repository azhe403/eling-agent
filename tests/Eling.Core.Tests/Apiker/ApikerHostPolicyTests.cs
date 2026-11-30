using Eling.Core.Apiker;
using Xunit;

namespace Eling.Core.Tests.Apiker;

public class ApikerHostPolicyTests
{
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-11-30T00:00:00Z");

    private static ApikerHostRule Rule(string host) => new(host, true, Stamp, null);

    private static ApikerConfig Config(bool restrict, string[] allowed, string[] blocked) =>
        new(30, 262144, 5, restrict, allowed.Select(Rule).ToList(), blocked.Select(Rule).ToList(), Stamp);

    [Fact]
    public void Unrestricted_AllowsAnyHost()
    {
        var policy = ApikerHostPolicy.FromConfig(Config(false, [], ["blocked.example"]));

        Assert.True(policy.Allows("anything.example"));
        Assert.False(policy.Allows("blocked.example"));
    }

    [Fact]
    public void Restricted_OnlyAllowsListedHosts()
    {
        var policy = ApikerHostPolicy.FromConfig(Config(true, ["*.example.com"], []));

        Assert.True(policy.Allows("api.example.com"));
        Assert.True(policy.Allows("deep.api.example.com"));
        Assert.False(policy.Allows("example.com"));
        Assert.False(policy.Allows("other.org"));
    }

    [Fact]
    public void BlockedWinsOverAllowed()
    {
        var policy = ApikerHostPolicy.FromConfig(Config(true, ["api.example.com"], ["api.example.com"]));

        Assert.False(policy.Allows("api.example.com"));
        Assert.True(policy.IsBlocked("API.EXAMPLE.COM"));
    }

    [Fact]
    public void BlankAndStarRules_AreDropped()
    {
        var policy = ApikerHostPolicy.FromConfig(Config(true, ["", "   ", "*"], []));

        Assert.False(policy.Allows("anything.example"));
    }
}
