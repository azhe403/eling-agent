using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Databases page: the connection tree, the schema browser, the table
/// browse pager and the SQL editor, driven through the shared HTTP endpoints.
/// </summary>
public class DatabasesViewModelTests
{
    private const string ConnectionsJson = """
        [
          {"id":"c1","name":"Local SQLite","provider":"Sqlite","environment":"Development","hasConnectionString":true,"allowAgentMutations":true,"requireApprovalForMutations":false,"isServerLevel":false,"readOnly":false,"details":{"host":null,"port":null,"database":null,"username":null,"filePath":"C:\\data\\app.db"}},
          {"id":"c2","name":"Orders MySQL","provider":"MySql","environment":"Production","hasConnectionString":true,"allowAgentMutations":true,"requireApprovalForMutations":true,"isServerLevel":true,"readOnly":false,"details":{"host":"db.local","port":3306,"database":null,"username":"root","filePath":null}},
          {"id":"c3","name":"Cache Redis","provider":"Redis","environment":"Development","hasConnectionString":true,"isServerLevel":false}
        ]
        """;

    private const string SchemaJson = """
        {"tables":[
           {"name":"memories","kind":"table",
            "columns":[
              {"name":"id","dataType":"TEXT","isNullable":false,"isPrimaryKey":true,"maxLength":null},
              {"name":"content","dataType":"TEXT","isNullable":true,"isPrimaryKey":false,"maxLength":50}],
            "foreignKeys":[{"name":"fk_memories_ws","column":"workspace_id","referencesTable":"workspaces","referencesColumn":"id"}],
            "indexes":[{"name":"idx_content","isUnique":false,"columns":["content"]}]}],
         "databases":[],"source":"live"}
        """;

    private const string BrowseJson = """
        {"columns":["id","content"],"rows":[["m1","hello"],["m2",null]],"truncated":true,
         "total":250,"fromCache":true,"cachedAt":"2026-12-13T00:00:00Z","cacheTtlSeconds":100}
        """;

    private const string QueryJson = """
        {"columns":["count"],"rows":[[2]],"truncated":false,"fromCache":false}
        """;

    private const string MutateJson = """{"affectedRows":3,"truncated":false}""";

    private const string MutateRefusalJson = """
        {"code":"forbidden","message":"mutations not allowed on read-only connection","data":null}
        """;

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];
        public HttpStatusCode MutateStatus { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Requests)
            {
                Requests.Add($"{request.Method} {uri.PathAndQuery}");
                Bodies.Add(body);
            }

            var path = uri.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/api/databases", StringComparison.Ordinal))
            {
                return Json(Envelope(ConnectionsJson));
            }

            if (path.EndsWith("/schema", StringComparison.Ordinal))
            {
                return Json(Envelope(SchemaJson));
            }

            if (path.EndsWith("/databases", StringComparison.Ordinal))
            {
                return Json(Envelope("""["orders","billing"]"""));
            }

            if (path.EndsWith("/browse", StringComparison.Ordinal))
            {
                return Json(Envelope(BrowseJson));
            }

            if (path.EndsWith("/query", StringComparison.Ordinal))
            {
                return Json(Envelope(QueryJson));
            }

            if (path.EndsWith("/mutate", StringComparison.Ordinal))
            {
                return MutateStatus == HttpStatusCode.OK
                    ? Json(Envelope(MutateJson))
                    : new HttpResponseMessage(MutateStatus) { Content = new StringContent(MutateRefusalJson) };
            }

            return Json(Envelope("{}"));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static (DatabasesViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new DatabasesViewModel(api, NullLogger<DatabasesViewModel>.Instance), handler);
    }

    [Fact]
    public async Task LoadAsync_BuildsTheTree_AndOpensTheFirstSqlConnection()
    {
        var (vm, _) = Create();

        await vm.LoadAsync();

        Assert.Equal(3, vm.Connections.Count);
        Assert.Equal("c1", vm.SelectedConnection?.Id);
        var table = Assert.Single(vm.Connections[0].Children);
        Assert.Equal("memories", table.Label);
        Assert.True(vm.Connections[0].IsLoaded);
    }

    [Fact]
    public async Task SelectingAServerLevelConnection_LoadsItsDatabases()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();

        var server = vm.Connections[1];
        await vm.SelectAsync(server);

        Assert.Equal(["orders", "billing"], server.Children.Select(child => child.Label));
        Assert.Contains("POST /api/databases/c2/databases?refresh=false", handler.Requests);
    }

    [Fact]
    public async Task SelectingADatabase_LoadsItsTables_ScopedToThatDatabase()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var server = vm.Connections[1];
        await vm.SelectAsync(server);

        await vm.SelectAsync(server.Children[0]);

        var table = Assert.Single(server.Children[0].Children);
        Assert.Equal("memories", table.Label);
        Assert.Equal("orders", table.Database);
        Assert.Contains(handler.Requests, url => url.Contains("/api/databases/c2/schema") && url.Contains("database=orders"));
    }

    [Fact]
    public async Task SelectingATable_LoadsTheSchemaAndTheFirstBrowsePage()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();

        await vm.SelectAsync(vm.Connections[0].Children[0]);

        Assert.True(vm.IsTableSelected);
        Assert.Equal(2, vm.TableColumns.Count);
        Assert.Contains("PK", vm.TableColumns[0].Flags);
        Assert.Equal("TEXT(50)", vm.TableColumns[1].Type);
        Assert.Single(vm.TableForeignKeys);
        Assert.Single(vm.TableIndexes);
        Assert.Equal(2, vm.BrowseResult.Rows.Count);
        Assert.Equal("hello", vm.BrowseResult.Rows[0].Cells[1]);
        Assert.Equal("NULL", vm.BrowseResult.Rows[1].Cells[1]);
        Assert.Equal("page 1 of 3", vm.PageLabel);
        Assert.Contains("from cache", vm.BrowseResult.Note);
        var browseBody = Assert.Single(handler.Bodies, body => body.Contains("\"table\":\"memories\""));
        Assert.Contains("\"page\":1", browseBody);
    }

    [Fact]
    public async Task BrowseNextPage_RequestsTheNextPage()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        await vm.SelectAsync(vm.Connections[0].Children[0]);

        await vm.NextPageCommand.Execute().FirstAsync().ToTask();

        Assert.Equal(2, vm.BrowsePage);
        Assert.Contains("\"page\":2", handler.Bodies.Last());
    }

    [Fact]
    public async Task RunQuery_ReadStatement_UsesTheQueryEndpoint()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.QueryText = "SELECT count(*) FROM memories";

        await vm.RunQueryCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("POST /api/databases/c1/query", handler.Requests);
        var row = Assert.Single(vm.QueryResult.Rows);
        Assert.Equal("2", row.Cells[0]);
        Assert.False(vm.HasQueryError);
    }

    [Fact]
    public async Task RunQuery_WriteStatement_UsesTheMutateEndpoint()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.QueryText = "DELETE FROM memories WHERE 1 = 0";

        await vm.RunQueryCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("POST /api/databases/c1/mutate", handler.Requests);
        Assert.Equal("3 rows affected", vm.QueryResult.Summary);
        Assert.False(vm.HasQueryError);
    }

    [Fact]
    public async Task RunQuery_BackendRefusal_SurfacesTheMessage()
    {
        var (vm, handler) = Create();
        handler.MutateStatus = HttpStatusCode.Forbidden;
        await vm.LoadAsync();
        vm.QueryText = "DELETE FROM memories";

        await vm.RunQueryCommand.Execute().FirstAsync().ToTask();

        Assert.True(vm.HasQueryError);
        Assert.Contains("mutations not allowed", vm.QueryError);
    }

    [Fact]
    public async Task OpenTableSql_FillsTheEditorWithAQuotedSelect()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        await vm.SelectAsync(vm.Connections[0].Children[0]);

        await vm.OpenTableSqlCommand.Execute().FirstAsync().ToTask();

        Assert.Equal("SELECT * FROM \"memories\" LIMIT 100;", vm.QueryText);
    }

    [Fact]
    public async Task SelectingARedisConnection_MarksThePageUnsupported()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();

        await vm.SelectAsync(vm.Connections[2]);

        Assert.True(vm.IsUnsupportedProvider);
        Assert.False(vm.IsTableSelected);
    }
}
