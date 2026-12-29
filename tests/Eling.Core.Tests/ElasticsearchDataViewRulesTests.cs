using Eling.Core.Database;

namespace Eling.Core.Tests;

public class ElasticsearchDataViewRulesTests
{
    [Fact]
    public void Normalize_DefaultsTheNameToThePattern_AndCanonicalisesTheList()
    {
        var view = ElasticsearchDataViewRules.Normalize(new ElasticsearchDataView("", " traces-app* , app-* ,logs-app*"));

        Assert.Equal(new ElasticsearchDataView("traces-app*,app-*,logs-app*", "traces-app*,app-*,logs-app*"), view);
    }

    [Fact]
    public void Normalize_KeepsAGivenName()
    {
        var view = ElasticsearchDataViewRules.Normalize(new ElasticsearchDataView("  App traffic  ", "app-*"));

        Assert.Equal("App traffic", view.Name);
        Assert.Equal("app-*", view.Pattern);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("app-*,")]
    [InlineData("APP-*")]
    [InlineData(".kibana*")]
    [InlineData("logs/app*")]
    [InlineData("<logs-{now/d}>")]
    [InlineData("cluster:logs*")]
    [InlineData("app?")]
    [InlineData("app name*")]
    public void NormalizePattern_RefusesAPatternThatIsNotAPlainIndexPattern(string pattern)
    {
        Assert.Throws<ArgumentException>(() => ElasticsearchDataViewRules.NormalizePattern(pattern));
    }

    [Fact]
    public void NormalizePattern_RefusesALongPattern()
    {
        var longPattern = string.Join(",", Enumerable.Repeat("app-logs-*", 40));

        Assert.Throws<ArgumentException>(() => ElasticsearchDataViewRules.NormalizePattern(longPattern));
    }

    [Fact]
    public void NormalizePattern_RefusesTooManyPatterns()
    {
        var many = string.Join(",", Enumerable.Range(0, ElasticsearchDataViewRules.MaxPartsPerPattern + 1).Select(i => $"app{i}-*"));

        Assert.Throws<ArgumentException>(() => ElasticsearchDataViewRules.NormalizePattern(many));
    }

    [Fact]
    public void NormalizeAll_RefusesMoreViewsThanTheLimit()
    {
        var views = Enumerable.Range(0, ElasticsearchDataViewRules.MaxViewsPerConnection + 1)
            .Select(i => new ElasticsearchDataView("", $"app{i}-*"));

        Assert.Throws<ArgumentException>(() => ElasticsearchDataViewRules.NormalizeAll(views));
    }

    [Fact]
    public void NormalizeAll_OfNothingIsEmpty()
    {
        Assert.Empty(ElasticsearchDataViewRules.NormalizeAll(null));
    }
}
