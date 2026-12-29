using Eling.Desktop.Models;
using Eling.Desktop.Services;

namespace Eling.Desktop.Tests;

/// <summary>The index list's date folding, its search and the highlight of a match.</summary>
public class EsIndexGroupingTests
{
    private static EsIndexDto Index(string name, long? docs = 0) => new(name, "green", "open", docs, 0);

    [Theory]
    [InlineData("app-1.0-error-2026.12.23", "app-1.0-error-yyyy.MM.dd", "20261223")]
    [InlineData("app-1.0-error-2026-12-23", "app-1.0-error-yyyy-MM-dd", "20261223")]
    [InlineData("app-1.0-error-20261223", "app-1.0-error-yyyyMMdd", "20261223")]
    [InlineData("app-1.0-error-2026.12", "app-1.0-error-yyyy.MM", "202612")]
    [InlineData("app-1.0-error-2026.12.23-000001", "app-1.0-error-yyyy.MM.dd-NNNNNN", "20261223")]
    [InlineData("logs-2026.12.23-000002", "logs-yyyy.MM.dd-NNNNNN", "20261223")]
    public void TryParseDate_WritesTheDateAsItsFormat(string name, string key, string date)
    {
        Assert.True(EsIndexGrouping.TryParseDate(name, out var actualKey, out var actualDate, out _));
        Assert.Equal(key, actualKey);
        Assert.Equal(date, actualDate);
    }

    [Theory]
    [InlineData("search-7.17.0")]
    [InlineData("app-2026.13.01")]
    [InlineData("app-2026.12.32")]
    [InlineData("orders")]
    public void TryParseDate_RejectsVersionsOutOfRangeAndPlainNames(string name)
    {
        Assert.False(EsIndexGrouping.TryParseDate(name, out _, out _, out _));
    }

    [Fact]
    public void Group_FoldsAFamilyNewestFirstAndKeepsALoneIndexPlain()
    {
        var older = Index("app-1.0-error-2026.12.23", 5);
        var newer = Index("app-1.0-error-2026.12.24", 7);
        var lone = Index("billing-2026.12.23", 3);

        var entries = EsIndexGrouping.Group([older, newer, lone]);

        Assert.Equal(2, entries.Count);
        var group = Assert.Single(entries, entry => entry.IsGroup);
        Assert.Equal("app-1.0-error-yyyy.MM.dd", group.Key);
        Assert.Equal(new[] { newer, older }, group.Indices);
        Assert.Equal(12, group.DocsCount);
        var plain = Assert.Single(entries, entry => !entry.IsGroup);
        Assert.Equal("billing-2026.12.23", plain.Key);
        Assert.Equal(new[] { lone }, plain.Indices);
    }

    [Fact]
    public void Group_NeverTakesInANameWithAnotherPrefixAfterTheDate()
    {
        var plain = Index("x-otel-2026.12.23");
        var traces = Index("x-otel-traces-2026.12.23");
        var tracesNext = Index("x-otel-traces-2026.12.24");

        var entries = EsIndexGrouping.Group([plain, traces, tracesNext]);

        var group = Assert.Single(entries, entry => entry.IsGroup);
        Assert.Equal("x-otel-traces-yyyy.MM.dd", group.Key);
        Assert.Equal(new[] { tracesNext, traces }, group.Indices);
        Assert.Equal(plain, Assert.Single(entries, entry => !entry.IsGroup).Indices[0]);
    }

    [Fact]
    public void Group_OrdersEntriesByLabel()
    {
        var entries = EsIndexGrouping.Group([Index("beta"), Index("alpha-2026.12.23"), Index("alpha-2026.12.24")]);

        Assert.Equal(new[] { "alpha-*", "beta" }, entries.Select(entry => entry.Label).ToArray());
    }

    [Fact]
    public void Group_WithholdsTheTotalWhenAnyMemberCountIsUnknown()
    {
        var known = Index("metrics-2026.12.23", 5);
        var withheld = Index("metrics-2026.12.24", null);

        var group = Assert.Single(EsIndexGrouping.Group([known, withheld]));

        Assert.True(group.IsGroup);
        Assert.Null(group.DocsCount);
    }

    [Fact]
    public void Filter_MatchesASubstringIgnoringCase_AndAnEmptyQueryKeepsAll()
    {
        var indices = new[] { Index("app-error-2026.12.23"), Index("orders") };

        Assert.Equal(indices, EsIndexGrouping.Filter(indices, "  "));
        Assert.Equal(new[] { "app-error-2026.12.23" }, EsIndexGrouping.Filter(indices, "ERROR").Select(i => i.Name).ToArray());
    }

    [Fact]
    public void Highlight_SplitsAroundEachMatchKeepingItsCase()
    {
        var parts = EsIndexGrouping.Highlight("Orders-Orders", "orders");

        Assert.Equal(
            new[] { new EsNamePart("Orders", true), new EsNamePart("-", false), new EsNamePart("Orders", true) },
            parts.ToArray());
    }

    [Fact]
    public void Highlight_IsOnePlainPieceWithoutAQuery()
    {
        Assert.Equal(new[] { new EsNamePart("orders", false) }, EsIndexGrouping.Highlight("orders", "").ToArray());
    }

    [Theory]
    [InlineData("app-k8s-dev-2026.12.23", "app-k8s-dev-*")]
    [InlineData("app-k8s-dev-2026-12-23", "app-k8s-dev-*")]
    [InlineData("app-k8s-dev-20261223", "app-k8s-dev-*")]
    [InlineData("app-k8s-dev-2026.12", "app-k8s-dev-*")]
    [InlineData("app-k8s-dev-2026.12.23-000001", "app-k8s-dev-*")]
    public void Group_LabelsAFamilyWithTheDateWrittenAsAStar(string name, string label)
    {
        var entries = EsIndexGrouping.Group([Index(name)], foldSingles: true);

        Assert.Equal(label, Assert.Single(entries).Label);
    }

    [Fact]
    public void Group_FoldsALoneDatedIndexOnlyWhenAsked()
    {
        var only = Index("app-k8s-dev-2026.12.23");

        var plain = EsIndexGrouping.Group([only]);
        var folded = EsIndexGrouping.Group([only], foldSingles: true);

        Assert.False(Assert.Single(plain).IsGroup);
        Assert.True(Assert.Single(folded).IsGroup);
        Assert.Equal("app-k8s-dev-*", Assert.Single(folded).Label);
        Assert.Equal(new[] { only }, Assert.Single(folded).Indices);
    }

    [Fact]
    public void Group_KeepsAnUndatedIndexPlainEvenWhenSinglesFold()
    {
        var plain = Index("orders");

        var entries = EsIndexGrouping.Group([plain], foldSingles: true);

        Assert.False(Assert.Single(entries).IsGroup);
    }

    [Fact]
    public void Group_PrefixFamilyStaysApartFromALongerName()
    {
        var entries = EsIndexGrouping.Group(
            [Index("x-otel-2026.12.23"), Index("x-otel-traces-2026.12.23"), Index("x-otel-traces-2026.12.24")],
            foldSingles: true);

        Assert.Equal(new[] { "x-otel-*", "x-otel-traces-*" }, entries.Select(entry => entry.Label).ToArray());
        Assert.Equal(new[] { 1, 2 }, entries.Select(entry => entry.Indices.Count).ToArray());
    }
}
