using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Tests;

/// <summary>Hand-written data views: the filter, the row a view shows, and the connection form's payload.</summary>
public class EsDataViewTests
{
    private static readonly EsDataViewDto Apps = new("Apps", "app-*,traces-app*");
    private static readonly EsDataViewDto Logs = new("logs-app*", "logs-app*");

    [Fact]
    public void FilterDataViews_MatchesTheNameOrThePattern_IgnoringCase()
    {
        Assert.Equal(new[] { Apps }, EsIndexGrouping.FilterDataViews([Apps, Logs], "TRACES").ToArray());
        Assert.Equal(new[] { Apps, Logs }, EsIndexGrouping.FilterDataViews([Apps, Logs], "app").ToArray());
        Assert.Equal(new[] { Apps, Logs }, EsIndexGrouping.FilterDataViews([Apps, Logs], "  ").ToArray());
    }

    [Fact]
    public void DataViewRow_OpensItsPatternAsOneTarget_AndIsNotAGroup()
    {
        var row = new EsIndexRow(Apps, "");

        Assert.Equal("Apps", row.Name);
        Assert.Equal("app-*,traces-app*", row.Target);
        Assert.True(row.IsDataView);
        Assert.False(row.IsGroup);
    }

    [Fact]
    public void FormPayload_CarriesTheDataViewsOfAnElasticsearchConnectionOnly()
    {
        var stored = new DatabaseConnectionDto(
            "es-1", "search@local", "Elasticsearch", "Development",
            ShowIndicesAsDataViews: true,
            DataViews: [new EsDataViewDto("Apps", "app-*")]);
        var form = new DatabaseConnectionFormViewModel(stored, []);

        var body = form.Payload();

        Assert.Equal(true, body["showIndicesAsDataViews"]);
        var views = Assert.IsType<List<Dictionary<string, object?>>>(body["dataViews"]);
        Assert.Equal("app-*", views[0]["pattern"]);
        Assert.Equal("Apps", views[0]["name"]);
    }

    [Fact]
    public void FormPayload_ForAnotherProvider_CarriesNoDataViews()
    {
        var stored = new DatabaseConnectionDto("sql-1", "local", "Sqlite", "Development");
        var form = new DatabaseConnectionFormViewModel(stored, []);

        Assert.False(form.Payload().ContainsKey("dataViews"));
    }
}
