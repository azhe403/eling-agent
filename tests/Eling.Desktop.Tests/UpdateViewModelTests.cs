using System.Net;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>Settings, Updates: status, the confirmed install and a backend that restarts meanwhile.</summary>
[Collection(AvaloniaCollection.Name)]
public class UpdateViewModelTests
{
    private const string Available = """
        {"currentVersion":"1.0.0","latestVersion":"1.1.0","updateAvailable":true,"releaseUrl":null,"installedVersion":"1.0.0","restartRequired":false,"installSupported":true,"lastUpdate":null,"install":null}
        """;

    private readonly PageTestBackend _backend = new();
    private readonly UpdateViewModel _page;

    public UpdateViewModelTests()
    {
        _backend.Answers["GET /api/update/status"] = Available;
        _backend.Answers["POST /api/update/install"] = """{"phase":"downloading","percent":10,"message":null,"running":true,"result":null}""";
        _backend.Answers["GET /api/update/install-status"] = """{"phase":"idle","percent":0,"message":null,"running":false,"result":null}""";
        _page = new UpdateViewModel(_backend.Api(), NullLogger.Instance, TimeSpan.Zero);
    }

    [Fact]
    public async Task Load_ShowsAvailableUpdate()
    {
        await _page.LoadAsync();
        Assert.Equal("Eling update available", _page.TitleText);
        Assert.True(_page.CanInstall);
    }

    [Fact]
    public async Task Load_Failure_SaysWhy()
    {
        _backend.Answers.Remove("GET /api/update/status");
        await _page.LoadAsync();
        Assert.True(_page.Message.IsError);
    }

    [Fact]
    public async Task Install_NeedsConfirmation()
    {
        await _page.LoadAsync();
        await _page.InstallAsync();
        Assert.DoesNotContain("POST /api/update/install", _backend.Requests);
    }

    [Fact]
    public async Task Install_SurvivesRestart()
    {
        await _page.LoadAsync();
        _backend.Unreachable["GET /api/update/install-status"] = 3;
        _page.AskInstall();
        await _page.InstallAsync();
        Assert.False(_page.IsRunning);
        Assert.False(_page.IsWaitingForBackend);
        Assert.StartsWith("Eling restarted", _page.Message.Text);
    }

    [Fact]
    public async Task Install_Refused_SaysWhy()
    {
        await _page.LoadAsync();
        _backend.Status["POST /api/update/install"] = HttpStatusCode.InternalServerError;
        _page.AskInstall();
        await _page.InstallAsync();
        Assert.True(_page.Message.IsError);
        Assert.False(_page.IsRunning);
    }
}
