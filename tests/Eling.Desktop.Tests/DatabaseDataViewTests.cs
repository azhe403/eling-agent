using System.Net;
using System.Text;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The explorer tabs, the data card, the DDL view and the grouping of the Databases page.</summary>
public class DatabaseDataViewTests
{
    private const string Connections = """[{"id":"c1","name":"Shop","provider":"Sqlite","environment":"Development","group":"a/b"}]""";

    private const string Schema = """
        {"tables":[{"name":"customers","kind":"table",
          "columns":[{"name":"id","dataType":"INTEGER","isNullable":false,"isPrimaryKey":true},
                     {"name":"name","dataType":"TEXT","isNullable":true,"isPrimaryKey":false}],
          "foreignKeys":[],"indexes":[]}]}
        """;

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpStatusCode MutateStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Requests.Add($"{request.Method} {request.RequestUri.PathAndQuery}");
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var data = path.EndsWith("/schema", StringComparison.Ordinal) ? Schema
                : path.EndsWith("/browse", StringComparison.Ordinal) ? """{"columns":["id","name"],"rows":[[1,"007"]],"truncated":false,"total":1,"fromCache":false,"cacheTtlSeconds":604800}"""
                : path.EndsWith("/query", StringComparison.Ordinal) ? """{"columns":["sql"],"rows":[["CREATE TABLE customers(id)"]],"truncated":false}"""
                : path.EndsWith("/mutate", StringComparison.Ordinal) ? """{"affectedRows":1,"truncated":false}"""
                : path.EndsWith("/api/databases", StringComparison.Ordinal) ? Connections
                : "{}";
            var status = path.EndsWith("/mutate", StringComparison.Ordinal) ? MutateStatus : HttpStatusCode.OK;
            return new HttpResponseMessage(status)
            {
                Content = new StringContent("{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}", Encoding.UTF8, "application/json"),
            };
        }
    }

    private static async Task<(DatabasesViewModel Vm, StubHandler Handler)> OpenTableAsync()
    {
        var handler = new StubHandler();
        var client = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var vm = new DatabasesViewModel(client, NullLogger<DatabasesViewModel>.Instance);
        await vm.LoadAsync();
        await vm.SelectAsync(vm.Connections[0].Children[0]);
        return (vm, handler);
    }

    [Fact]
    public async Task PickingATable_OpensATabOnTheDataView()
    {
        var (vm, _) = await OpenTableAsync();

        var tab = Assert.Single(vm.Tabs);
        Assert.Equal("customers", tab.Title);
        Assert.True(vm.IsDataView);
        Assert.Equal("Data · customers", vm.Data.Title);
        Assert.Equal("Total rows: 1 (showing 1)", vm.Data.FooterText);
        Assert.StartsWith("live · cached · just now · expires in", vm.Data.CacheText);

        await vm.CloseTabAsync(tab);
        Assert.Empty(vm.Tabs);
        Assert.False(vm.IsTableSelected);
    }

    [Fact]
    public async Task SortAndFilter_AreSentWithTheBrowse()
    {
        var (vm, handler) = await OpenTableAsync();

        vm.Data.AddCondition();
        vm.Data.Tab!.Filters[0].Value = "1";
        await vm.Data.CycleSortAsync("name");

        var body = handler.Bodies.Last();
        Assert.Contains("\"filters\":[{\"column\":\"id\",\"op\":\"eq\",\"value\":\"1\"", body);
        Assert.Contains("\"sort\":[{\"column\":\"name\",\"order\":\"asc\"}]", body);
    }

    [Fact]
    public async Task EditingACell_UpdatesByPrimaryKey_AndKeepsTheTextWhenItFails()
    {
        var (vm, handler) = await OpenTableAsync();
        handler.MutateStatus = HttpStatusCode.BadRequest;
        var cell = vm.Data.Rows[0].Cells[1];

        vm.Data.StartEdit(cell);
        cell.Draft = "O'Brien";
        await vm.Data.CommitEditAsync(cell);

        Assert.Contains("UPDATE \\u0022customers\\u0022 SET \\u0022name\\u0022 = \\u0027O\\u0027\\u0027Brien\\u0027 WHERE \\u0022id\\u0022 = 1", handler.Bodies.Last());
        Assert.True(cell.IsEditing);
        Assert.Equal("O'Brien", cell.Draft);
        Assert.True(vm.Data.HasError);
    }

    [Fact]
    public async Task DeletingARow_AsksFirst()
    {
        var (vm, handler) = await OpenTableAsync();

        vm.Data.AskDelete(vm.Data.Rows[0]);
        Assert.DoesNotContain(handler.Requests, request => request.EndsWith("/mutate", StringComparison.Ordinal));
        await vm.Data.DeleteAsync();

        Assert.Contains("POST /api/databases/c1/mutate", handler.Requests);
    }

    [Fact]
    public async Task DdlView_ReadsTheStatement()
    {
        var (vm, _) = await OpenTableAsync();

        await vm.ShowViewAsync("ddl");

        Assert.Equal("CREATE TABLE customers(id)", vm.DdlText);
    }

    [Fact]
    public async Task ManualGrouping_PutsTheConnectionInItsFolders()
    {
        var (vm, _) = await OpenTableAsync();

        vm.GroupGroup.Choices[4].Choose();

        var folder = Assert.Single(vm.Connections);
        Assert.Equal("a", folder.Label);
        Assert.Equal("b", Assert.Single(folder.Children).Label);
        Assert.Equal("Shop", folder.Children[0].Children[0].Label);
    }

    [Fact]
    public async Task SortChoice_IsSentToTheBackend()
    {
        var (vm, handler) = await OpenTableAsync();

        vm.SortGroup.Choices[2].Choose();
        await Task.Delay(50);

        Assert.Contains("GET /api/databases?sort=created&order=asc", handler.Requests);
    }

    /// <summary>A backslash at the end must not take the closing quote with it, or a delete could match other rows.</summary>
    [Theory]
    [InlineData("MySql", "'O''Brien \\\\'")]
    [InlineData("Sqlite", "'O''Brien \\'")]
    public void ALiteral_CannotLeaveItsQuotes(string provider, string expected) =>
        Assert.Equal(expected, TableSql.Literal(provider, "O'Brien \\", "varchar(50)"));
}
