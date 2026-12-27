using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Apiker tree with its Playground and folders, the menus on its rows, and what a save keeps.</summary>
public class ApikerTreeTests
{
    private const string Tree = """
        [{"id":"m1","name":"Shop","parentId":null,"children":[{"id":"m2","name":"Admin","parentId":"m1","children":[]}]}]
        """;

    private const string Shop = """
        {"module":{"id":"m1","name":"Shop","headers":[]},"environments":[],
         "specSources":[{"id":"s1","moduleId":"m1","kind":"url","url":"https://example.com/a.json","lastError":"HTTP 500"}],
         "requests":[
          {"id":"r1","moduleId":"m1","name":"GET /orders","source":"openapi","specSourceId":"s1","folder":"orders","steps":[{"kind":"http","method":"GET","pathOrUrl":"/orders"}]},
          {"id":"r2","moduleId":"m1","name":"Pay","source":"manual","steps":[{"kind":"http","method":"POST","pathOrUrl":"/pay"}]}]}
        """;

    private const string Admin = """
        {"module":{"id":"m2","name":"Admin","headers":[]},"environments":[],"specSources":[],
         "requests":[{"id":"r3","moduleId":"m2","name":"Users","source":"manual","steps":[{"kind":"http","method":"GET","pathOrUrl":"/users"}]}]}
        """;

    private const string Playground = """
        [{"id":"p1","name":"Ping","source":"curl","folder":"tools/net","steps":[{"kind":"http","method":"GET","pathOrUrl":"https://example.com/ping"}]}]
        """;

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string> Changes { get; } = [];

        public Dictionary<string, string> Answers { get; } = new(StringComparer.Ordinal)
        {
            ["tree"] = Tree,
            ["modules/m1"] = Shop,
            ["modules/m2"] = Admin,
            ["scratchpad"] = Playground,
            ["scratchpad/folders"] = """["empty","tools/net"]""",
            ["presets"] = "[]"
        };

        public string? Refusal { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath["/api/apiker/".Length..];
            if (request.Method == HttpMethod.Get) return Reply(HttpStatusCode.OK, Answers.GetValueOrDefault(path, "null"));

            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Changes.Add($"{request.Method} {path} {body}".Trim());
            return Refusal is null
                ? Reply(HttpStatusCode.OK, """{"id":"new","name":"new"}""")
                : Reply(HttpStatusCode.BadRequest, "null", Refusal);
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string data, string message = "ok") => new(status)
        {
            Content = new StringContent($$"""{"code":"ok","message":"{{message}}","data":{{data}}}""", Encoding.UTF8, "application/json")
        };
    }

    private static async Task<(ApikerViewModel Page, StubHandler Handler)> LoadAsync()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var page = new ApikerViewModel(api, NullLogger<ApikerViewModel>.Instance);
        await page.LoadAsync();
        return (page, handler);
    }

    private static ApikerTreeRow Row(ApikerViewModel page, string id) => page.ModuleRows.Single(row => row.Id == id);

    private static Task ToggleAsync(ApikerViewModel page, string id) =>
        page.ToggleModuleCommand.Execute(Row(page, id)).FirstAsync().ToTask();

    private static void Run(ApikerViewModel page, string id, string action) =>
        Row(page, id).Menu.Single(item => item.Text == action).Execute(null);

    [Fact]
    public async Task TheTree_ShowsThePlayground_AndTheRequestsOfEveryModule()
    {
        var (page, _) = await LoadAsync();

        Assert.Equal(["playground", "playground:empty", "playground:tools", "m1", "m1:orders", "r2", "m2", "r3"], page.ModuleRows.Select(row => row.Id));
        Assert.Equal([1, 0, 1], page.ModuleRows.Take(3).Select(row => row.Count));
        Assert.True(Row(page, "m1").HasImportError);

        await ToggleAsync(page, "m1:orders");
        await ToggleAsync(page, "playground");

        Assert.Equal(["playground", "m1", "m1:orders", "r1", "r2", "m2", "r3"], page.ModuleRows.Select(row => row.Id));
        Assert.Equal(2, Row(page, "r1").Depth);
    }

    [Fact]
    public async Task OpeningAFolder_KeepsTheOtherRows()
    {
        var (page, _) = await LoadAsync();
        var before = Row(page, "r3");

        await ToggleAsync(page, "m1:orders");

        Assert.Same(before, Row(page, "r3"));
    }

    [Fact]
    public async Task APlaygroundEntry_OpensWithoutAModule()
    {
        var (page, handler) = await LoadAsync();
        page.SelectedTreeRow = Row(page, "m1");
        await ToggleAsync(page, "playground:tools");
        await ToggleAsync(page, "playground:tools/net");

        page.SelectedTreeRow = Row(page, "p1");

        Assert.Null(page.SelectedModule);
        Assert.False(page.ShowsModuleSettings);
        Assert.Equal("https://example.com/ping", page.RequestPathDraft);
        page.RequestPathDraft = "https://example.com/pong";
        await page.SaveRequestPathCommand.Execute().FirstAsync().ToTask();
        Assert.Contains(handler.Changes, change => change.StartsWith("PUT scratchpad/p1/path", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AReload_KeepsWhatIsTyped()
    {
        var (page, _) = await LoadAsync();
        page.SelectedTreeRow = Row(page, "r2");
        page.RequestPathDraft = "/pay/now";
        page.GeneralName = "Shop 2";

        await page.LoadAsync();

        Assert.Equal("r2", page.SelectedTreeRow?.Id);
        Assert.Equal("/pay/now", page.RequestPathDraft);
        Assert.Equal("Shop 2", page.GeneralName);
    }

    [Fact]
    public async Task TheMenus_OfferWhatTheRowCanDo()
    {
        var (page, _) = await LoadAsync();
        await ToggleAsync(page, "m1:orders");

        Assert.Equal(["Rename", "Duplicate", "Detach from source", "Revert to spec", "Delete"], Row(page, "r1").Menu.Select(item => item.Text));
        Assert.Equal(["Rename", "Duplicate", "Delete"], Row(page, "r2").Menu.Select(item => item.Text));
        Assert.Equal(["New folder"], Row(page, "playground:empty").Menu.Select(item => item.Text));
        Assert.Contains("Module settings", Row(page, "m1").Menu.Select(item => item.Text));
        page.SelectedTreeRow = Row(page, "r1");
        Assert.True(page.IsRequestLocked);
    }

    [Fact]
    public async Task ImportingCurl_IntoAFolder_SendsItThere_AndWarnsAboutTheSource()
    {
        var (page, handler) = await LoadAsync();

        Run(page, "m1:orders", "Import curl");
        Assert.True(page.Dialog.HasWarning);
        await page.Dialog.ConfirmAsync();
        Assert.True(page.Dialog.HasError);
        page.Dialog.Name = "New order";
        page.Dialog.Command = "curl https://example.com/orders";
        await page.Dialog.ConfirmAsync();

        Assert.False(page.Dialog.IsOpen);
        var change = Assert.Single(handler.Changes);
        Assert.StartsWith("POST modules/m1/requests/curl", change);
        Assert.Contains("\"folder\":\"orders\"", change);
        Assert.True(Row(page, "m1:orders").IsExpanded);
    }

    [Fact]
    public async Task ARefusal_StaysInTheDialog_WithWhatWasTyped()
    {
        var (page, handler) = await LoadAsync();
        handler.Refusal = "That name is taken.";

        page.AskNewModule();
        page.Dialog.Name = "Shop";
        await page.Dialog.ConfirmAsync();

        Assert.True(page.Dialog.IsOpen);
        Assert.Equal("Shop", page.Dialog.Name);
        Assert.Contains("That name is taken.", page.Dialog.Error);
    }

    [Fact]
    public async Task DeletingAModule_SaysWhatGoesWithIt()
    {
        var (page, handler) = await LoadAsync();

        Run(page, "m1", "Module settings");
        page.AskDeleteSelectedModule();
        Assert.Contains("1 module below it and 3 requests", page.Dialog.Spec!.Message);
        Assert.Empty(handler.Changes);
        await page.Dialog.ConfirmAsync();

        Assert.Equal(["DELETE modules/m1"], handler.Changes);
    }

    [Fact]
    public async Task DuplicatingARequestOfASource_OffersAPresetFirst()
    {
        var (page, handler) = await LoadAsync();
        await ToggleAsync(page, "m1:orders");

        Run(page, "r1", "Duplicate");
        Assert.Equal("Create preset", page.Dialog.Spec!.ConfirmText);
        Assert.Empty(handler.Changes);
        await page.Dialog.AlternativeAsync();

        Assert.Equal(["POST requests/r1/duplicate"], handler.Changes);
    }

    [Fact]
    public void SavingAHeader_KeepsItsEnvironmentConditions()
    {
        var header = JsonSerializer.Deserialize<ApikerHeaderDto>(
            """{"name":"X-Key","value":"1","enabled":true,"onlyInEnvironments":["Dev"],"exceptInEnvironments":["Prod"]}""",
            JsonSerializerOptions.Web);

        var saved = JsonSerializer.Serialize(new ApikerHeaderDraft(header) { Value = "2" }.ToDto(), JsonSerializerOptions.Web);

        Assert.Contains("\"value\":\"2\"", saved);
        Assert.Contains("\"onlyInEnvironments\":[\"Dev\"]", saved);
        Assert.Contains("\"exceptInEnvironments\":[\"Prod\"]", saved);
    }

    [Fact]
    public void SavingAPreset_KeepsFieldsItDoesNotKnow()
    {
        const string saved = """{"later":{"a":1},"path":{"id":"7"},"formFields":[{"name":"file","value":"x","isFile":true}],"bodyType":"multipart","query":{"page":"5"},"queryOff":{"page":true},"queryDesc":{"page":"the page"}}""";

        var inputs = JsonNode.Parse(ApikerPanelInputs.Parse(saved).ToJson(saved))!;

        Assert.Equal(1, (int?)inputs["later"]!["a"]);
        Assert.Equal("7", (string?)inputs["path"]!["id"]);
        Assert.Equal("multipart", (string?)inputs["bodyType"]);
        Assert.True((bool?)inputs["formFields"]![0]!["isFile"]);
        Assert.Equal("the page", (string?)inputs["queryDesc"]!["page"]);
        Assert.True((bool?)inputs["queryOff"]!["page"]);
    }

    [Fact]
    public async Task AModuleClick_OnlySelectsIt()
    {
        var (page, _) = await LoadAsync();

        page.SelectedTreeRow = Row(page, "m1");

        Assert.Empty(page.Tabs);
        Assert.False(page.ShowsModuleSettings);
    }
}
