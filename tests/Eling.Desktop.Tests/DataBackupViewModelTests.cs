using System.Net;
using System.Net.Http;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>Settings, Data backup: loading, saving, deletions and a restore the backend does not answer.</summary>
[Collection(AvaloniaCollection.Name)]
public class DataBackupViewModelTests
{
    private const string Status = """
        {"settings":{"remoteUrl":"https://example.test/b.git","hasToken":true,"tokenFromEnvironment":false,"enabled":true,"debounceSeconds":30,"mirrorDirectory":"/srv/mirror","isConfigured":true},
         "lastRun":{"lastSyncAt":null,"lastSucceeded":true,"lastError":null},"commits":[{"hash":"0123456789","subject":"sync","committedAt":"2026-12-01T00:00:00Z"}]}
        """;

    private readonly PageTestBackend _backend = new();
    private readonly DataBackupViewModel _page;

    public DataBackupViewModelTests()
    {
        _backend.Answers["GET /api/data-backup/status"] = Status;
        _page = new DataBackupViewModel(_backend.Api(), NullLogger.Instance, TimeSpan.Zero);
    }

    [Fact]
    public async Task Load_ShowsStatus()
    {
        Assert.True(await _page.LoadAsync());
        Assert.Equal("in sync", _page.StateText);
        Assert.Equal("https://example.test/b.git", _page.RemoteUrl);
        Assert.Equal("01234567", _page.Commits[0].Detail[..8]);
    }

    [Fact]
    public async Task Load_Failure_SaysWhy()
    {
        _backend.Answers.Clear();
        Assert.False(await _page.LoadAsync());
        Assert.True(_page.Message.IsError);
    }

    [Fact]
    public async Task Reload_KeepsTypedFields()
    {
        await _page.LoadAsync();
        _page.RemoteUrl = "typed";
        await _page.LoadAsync();
        Assert.Equal("typed", _page.RemoteUrl);
    }

    [Fact]
    public async Task Save_Failure_KeepsTypedToken()
    {
        await _page.LoadAsync();
        _page.Token = "secret";
        _backend.Status["PUT /api/data-backup/config"] = HttpStatusCode.BadRequest;
        await _page.SaveAsync();
        Assert.Equal("secret", _page.Token);
        Assert.True(_page.Message.IsError);
    }

    [Fact]
    public async Task Save_EmptyToken_SendsNull()
    {
        await _page.LoadAsync();
        _backend.Answers["PUT /api/data-backup/config"] = "{}";
        await _page.SaveAsync();
        Assert.Contains("\"token\":null", _backend.Bodies["PUT /api/data-backup/config"]);
        Assert.Equal("Backup settings saved.", _page.Message.Text);
    }

    [Fact]
    public async Task Backup_WithPendingDeletions_Asks()
    {
        await _page.LoadAsync();
        _backend.Answers["POST /api/data-backup/backup"] =
            """{"ok":false,"changed":false,"written":0,"deleted":0,"error":"held","pendingDeletions":[{"kind":"memory","existing":3,"deleted":2}]}""";
        await _page.BackupNowAsync();
        Assert.True(_page.HasPendingDeletions);
        Assert.Equal("held", _page.Message.Text);
    }

    [Fact]
    public async Task Restore_AsksFirst_ThenReports()
    {
        await _page.LoadAsync();
        await _page.RestoreAsync();
        Assert.DoesNotContain(_backend.Requests, request => request.Contains("restore"));

        _backend.Answers["POST /api/data-backup/restore"] =
            """{"ok":true,"error":null,"imported":{"memory":2},"pruned":{},"conflicts":[],"errors":[],"identical":1}""";
        _page.AskRestore();
        await _page.RestoreAsync();
        Assert.Contains("2 imported", _page.RestoreReportText);
        Assert.False(_page.IsRestoreAsked);
    }

    [Fact]
    public async Task Restore_BackendGone_WaitsForIt()
    {
        await _page.LoadAsync();
        _backend.Unreachable["POST /api/data-backup/restore"] = 1;
        _backend.Unreachable["GET /api/data-backup/status"] = 2;
        _page.AskRestore();
        await _page.RestoreAsync();
        Assert.False(_page.IsBusy);
        Assert.StartsWith("Eling is back", _page.Message.Text);
    }
}
