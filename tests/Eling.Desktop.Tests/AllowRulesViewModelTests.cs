using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The allow patterns list: loading states, adding, editing and removing through the backend routes.</summary>
public class AllowRulesViewModelTests
{
    private const string Route = "/api/agent/allow-rules";
    private const string Refused = "A pattern is one plain command, optionally ending in *.";

    private static string Envelope(string message, string data = "null") =>
        "{\"code\":\"ok\",\"message\":\"" + message + "\",\"data\":" + data + "}";

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body) };

    private static AllowRulesViewModel Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return new AllowRulesViewModel(api);
    }

    [Fact]
    public async Task Load_ShowsThePatternsInTheOrderTheServerSendsThem()
    {
        var vm = Create(_ => Json(HttpStatusCode.OK, Envelope("read", "[\"git status *\",\"ls *\"]")));

        await vm.LoadAsync();

        Assert.Equal(["git status *", "ls *"], vm.Items.Select(row => row.Pattern));
        Assert.Equal("", vm.Status);
        Assert.False(vm.IsUnsupported);
    }

    [Fact]
    public async Task Load_SaysSoWhenNothingIsSaved()
    {
        var vm = Create(_ => Json(HttpStatusCode.OK, Envelope("read", "[]")));

        await vm.LoadAsync();

        Assert.Empty(vm.Items);
        Assert.Equal("No saved patterns yet. Commands ask until you save one.", vm.Status);
    }

    [Fact]
    public async Task Load_SaysSoWhenTheListCannotBeRead()
    {
        var vm = Create(_ => Json(HttpStatusCode.InternalServerError, Envelope("boom")));

        await vm.LoadAsync();

        Assert.Equal("Could not load the saved patterns.", vm.Status);
        Assert.False(vm.IsUnsupported);
    }

    [Fact]
    public async Task Load_SaysSoWhenTheBackendPredatesPatterns()
    {
        var vm = Create(_ => Json(HttpStatusCode.NotFound, Envelope("missing")));

        await vm.LoadAsync();

        Assert.True(vm.IsUnsupported);
        Assert.Contains("predates allow patterns", vm.Status);
    }

    [Fact]
    public async Task Add_RefusedPattern_ShowsTheBackendReasonAndKeepsTheText()
    {
        var vm = Create(request => request.Method == HttpMethod.Post
            ? Json(HttpStatusCode.BadRequest, Envelope(Refused))
            : Json(HttpStatusCode.OK, Envelope("read", "[]")));
        vm.NewPattern = "*";

        await vm.AddAsync();

        Assert.True(vm.AddMessage.IsError);
        Assert.Equal(Refused, vm.AddMessage.Text);
        Assert.Equal("*", vm.NewPattern);
    }

    [Fact]
    public async Task Add_SavedPattern_ClearsTheTextAndReloadsTheList()
    {
        var saved = false;
        var vm = Create(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                saved = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return Json(HttpStatusCode.OK, Envelope("read", saved ? "[\"git diff *\"]" : "[]"));
        });
        vm.NewPattern = " git diff * ";

        await vm.AddAsync();

        Assert.Equal("", vm.NewPattern);
        Assert.False(vm.AddMessage.HasText);
        Assert.Equal(["git diff *"], vm.Items.Select(row => row.Pattern));
    }

    [Fact]
    public async Task Edit_RefusedReplacement_KeepsTheRowEditingWithTheReason()
    {
        var vm = Create(request => request.Method == HttpMethod.Put
            ? Json(HttpStatusCode.BadRequest, Envelope(Refused))
            : Json(HttpStatusCode.OK, Envelope("read", "[\"ls *\"]")));
        await vm.LoadAsync();
        var row = vm.Items.Single();

        row.BeginEdit();
        row.EditText = "*";
        await row.SaveEditAsync();

        Assert.True(row.IsEditing);
        Assert.Equal(Refused, row.EditMessage.Text);
        Assert.Equal(["ls *"], vm.Items.Select(item => item.Pattern));
    }

    [Fact]
    public async Task Edit_SavedReplacement_ReloadsTheListWithTheNewPattern()
    {
        var changed = false;
        var vm = Create(request =>
        {
            if (request.Method == HttpMethod.Put)
            {
                changed = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return Json(HttpStatusCode.OK, Envelope("read", changed ? "[\"wc *\"]" : "[\"ls *\"]"));
        });
        await vm.LoadAsync();
        var row = vm.Items.Single();

        row.BeginEdit();
        row.EditText = "wc *";
        await row.SaveEditAsync();

        Assert.Equal(["wc *"], vm.Items.Select(item => item.Pattern));
        Assert.False(vm.Items.Single().IsEditing);
    }

    [Fact]
    public async Task Remove_DeletesThePatternAndReloads()
    {
        var removed = false;
        var vm = Create(request =>
        {
            if (request.Method == HttpMethod.Delete)
            {
                removed = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return Json(HttpStatusCode.OK, Envelope("read", removed ? "[]" : "[\"ls *\"]"));
        });
        await vm.LoadAsync();

        await vm.Items.Single().RemoveAsync();

        Assert.Empty(vm.Items);
        Assert.Equal("No saved patterns yet. Commands ask until you save one.", vm.Status);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
