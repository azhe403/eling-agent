using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Eling.Desktop.Views;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Shell page saves each change at once, on top of what is stored at that moment.</summary>
[Collection(AvaloniaCollection.Name)]
public class ShellSettingsViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public JsonObject Config { get; set; } = new()
        {
            ["enabled"] = false,
            ["restrictToAllowedDirectories"] = true,
            ["allowedDirectories"] = new JsonArray(new JsonObject { ["path"] = "/srv/one", ["enabled"] = true, ["createdAt"] = "2026-12-01T00:00:00+00:00", ["updatedAt"] = null }),
            ["blockedCommands"] = new JsonArray(),
            ["rootGuardrail"] = true,
            ["defaultTimeoutSeconds"] = 120,
            ["maxOutputBytes"] = 65536,
            ["fromALaterVersion"] = "kept"
        };

        public bool IsRefusing { get; set; }
        public int Saves { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("/api/shell/config", request.RequestUri!.AbsolutePath);
            if (request.Method == HttpMethod.Put)
            {
                if (IsRefusing) return ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, "The disk is full.");
                Saves++;
                Config = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            }

            var envelope = new JsonObject { ["code"] = "ok", ["message"] = "ok", ["data"] = Config.DeepClone() };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(envelope.ToJsonString()) };
        }
    }

    private readonly StubHandler _backend = new();
    private readonly ShellSettingsViewModel _page;

    public ShellSettingsViewModelTests()
    {
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(_backend, disposeHandler: false) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        _page = new ShellSettingsViewModel(
            api,
            new HostBrowseViewModel(api, NullLogger<HostBrowseViewModel>.Instance),
            NullLogger<ShellSettingsViewModel>.Instance);
    }

    [Fact]
    public async Task Toggle_KeepsWhatOthersChangedSinceThePageWasRead()
    {
        await _page.LoadAsync();
        Assert.False(_page.IsEnabled);
        _backend.Config["blockedCommands"] = new JsonArray(new JsonObject { ["pattern"] = "git push", ["enabled"] = true });

        await _page.ToggleEnabled();

        Assert.True(_page.IsEnabled);
        Assert.True((bool)_backend.Config["enabled"]!);
        Assert.Equal("git push", (string)_backend.Config["blockedCommands"]![0]!["pattern"]!);
        Assert.Equal("git push", Assert.Single(_page.Commands).Text);
        Assert.Equal("kept", (string)_backend.Config["fromALaterVersion"]!);
    }

    [Fact]
    public async Task RefusedChange_KeepsTheStoredState_AndSaysWhy()
    {
        await _page.LoadAsync();
        _backend.IsRefusing = true;

        await _page.ToggleEnabled();

        Assert.False(_page.IsEnabled);
        Assert.True(_page.SwitchMessage.IsError);
        Assert.Contains("The disk is full.", _page.SwitchMessage.Text);
        Assert.True(_page.IsReady);
    }

    [Fact]
    public async Task Rules_AreAddedOnce_SwitchedAndDeleted()
    {
        await _page.LoadAsync();

        _page.NewCommand = " git checkout ";
        await _page.AddCommand();
        Assert.Equal("", _page.NewCommand);
        _page.NewCommand = "GIT CHECKOUT";
        await _page.AddCommand();
        Assert.True(_page.CommandMessage.IsError);
        Assert.Equal("git checkout", Assert.Single(_page.Commands).Text);

        await _page.Directories[0].Toggle();
        Assert.False(Assert.Single(_page.Directories).IsEnabled);
        Assert.Equal("2026-12-01T00:00:00+00:00", (string)_backend.Config["allowedDirectories"]![0]!["createdAt"]!);

        await _page.OnBrowseClosedAsync("/srv/two");
        Assert.Equal(["/srv/one", "/srv/two"], _page.Directories.Select(row => row.Text));
        await _page.Directories[0].Delete();
        Assert.Equal("/srv/two", Assert.Single(_page.Directories).Text);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("two")]
    [InlineData("")]
    public async Task UnusableLimit_IsNotSent(string text)
    {
        await _page.LoadAsync();
        _page.TimeoutText = text;

        await _page.SaveLimitsAsync();

        Assert.True(_page.LimitMessage.IsError);
        Assert.Equal(0, _backend.Saves);
    }

    [Fact]
    public async Task Limits_AreSavedOnlyWhenTheyChanged()
    {
        await _page.LoadAsync();
        await _page.SaveLimitsAsync();
        Assert.Equal(0, _backend.Saves);

        _page.TimeoutText = "300";
        await _page.SaveLimitsAsync();

        Assert.Equal(1, _backend.Saves);
        Assert.Equal(300, (int)_backend.Config["defaultTimeoutSeconds"]!);
        Assert.Equal(65536, (int)_backend.Config["maxOutputBytes"]!);
        Assert.Equal("Saved.", _page.LimitMessage.Text);

        await _page.ToggleEnabled();
        Assert.Equal("", _page.SwitchMessage.Text);
    }

    [Fact]
    public void View_ConstructsFromItsXaml() => Assert.NotNull(new ShellSettingsView { DataContext = _page });
}
