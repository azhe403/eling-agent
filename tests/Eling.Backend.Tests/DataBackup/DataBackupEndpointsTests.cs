using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using CliWrap;
using CliWrap.Buffered;
using Eling.Backend.Bootstrap;
using Eling.Core.Git;
using Microsoft.AspNetCore.Builder;

namespace Eling.Backend.Tests.DataBackup;

// CreateSelfContained sets the process-global ELING_* data/skills dirs, so this
// class must join the serial collection that owns those variables.
[Collection(ElingDataDirCollection.Name)]
public sealed class DataBackupEndpointsTests : IAsyncLifetime, IDisposable
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private WebApplication? _app;
    private HttpClient? _client;
    private string _workRoot = "";
    private string _remote = "";

    public async Task InitializeAsync()
    {
        _workRoot = Path.Combine(Path.GetTempPath(), "eling-data-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workRoot);
        _remote = Path.Combine(_workRoot, "remote.git");
        await GitAsync(_workRoot, "init", "--bare", _remote);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: port);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };

        // A local path is a legitimate offline remote; automatic sync is off so
        // the background loop can never race the explicit calls under test.
        var configured = await _client.PutAsJsonAsync(
            "/api/data-backup/config",
            new { remoteUrl = _remote, enabled = false },
            WebJson);
        configured.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task BackupNow_WritesTheSnapshot_AndASecondRunIsANoOp()
    {
        var moduleId = await CreateModule("Orders");
        var memoryId = await CreateGlobalMemory("Global fact for backup.");

        var first = await BackupAsync();
        Assert.True(first.Ok, first.Error);
        Assert.True(first.Changed);
        Assert.Equal(1, first.Counts["modules"]);
        Assert.Equal(1, first.Counts["memories"]);

        var mirror = await GetMirrorDirectoryAsync();
        Assert.True(File.Exists(Path.Combine(mirror, "apiker", "modules", moduleId + ".json")));
        Assert.True(File.Exists(Path.Combine(mirror, "memories", memoryId + ".md")));
        Assert.Equal(1, await CommitCountAsync());

        var second = await BackupAsync();
        Assert.True(second.Ok, second.Error);
        Assert.False(second.Changed);
        Assert.Equal(1, await CommitCountAsync());

        var log = await _client!.GetFromJsonAsync<List<GitCommit>>("/api/data-backup/log", WebJson);
        var commit = Assert.Single(log!);
        Assert.StartsWith("backup ", commit.Subject);
    }

    [Fact]
    public async Task Restore_ReimportsAMissingItemById_AndKeepsLocalOnConflict()
    {
        await CreateModule("Orders");
        var memoryId = await CreateGlobalMemory("Original global fact.");
        Assert.True((await BackupAsync()).Ok);

        // Gone locally: restore brings the same id back from the mirror.
        var deleted = await _client!.DeleteAsync($"/api/global/memories/{memoryId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

        var restored = await RestoreAsync(prune: false, confirm: false);
        Assert.True(restored.Ok, restored.Error);
        Assert.Equal(1, restored.Imported["memories"]);

        var readBack = await _client.GetAsync($"/api/global/memories/{memoryId}");
        Assert.Equal(HttpStatusCode.OK, readBack.StatusCode);

        // Same id, different content: reported as a conflict, local value wins.
        var updated = await _client.PatchAsJsonAsync(
            $"/api/global/memories/{memoryId}",
            new { content = "Local truth wins." },
            WebJson);
        updated.EnsureSuccessStatusCode();

        var conflicted = await RestoreAsync(prune: false, confirm: false);
        Assert.True(conflicted.Ok, conflicted.Error);
        var conflict = Assert.Single(conflicted.Conflicts);
        Assert.Equal(memoryId, conflict.Id);

        var after = await _client.GetFromJsonAsync<JsonElement>($"/api/global/memories/{memoryId}", WebJson);
        Assert.Equal("Local truth wins.", after.GetProperty("content").GetString());
    }

    [Fact]
    public async Task Restore_PruneNeedsExplicitConfirmation()
    {
        await CreateModule("Kept");
        Assert.True((await BackupAsync()).Ok);
        var localOnly = await CreateModule("LocalOnly");

        var refused = await _client!.PostAsJsonAsync(
            "/api/data-backup/restore",
            new { prune = true },
            WebJson);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var pruned = await RestoreAsync(prune: true, confirm: true);
        Assert.True(pruned.Ok, pruned.Error);
        Assert.Equal(1, pruned.Pruned["modules"]);

        var tree = await _client.GetFromJsonAsync<List<JsonElement>>("/api/apiker/tree", WebJson);
        Assert.DoesNotContain(tree!, node => node.GetProperty("id").GetString() == localOnly);
        Assert.Contains(tree!, node => node.GetProperty("name").GetString() == "Kept");
    }

    [Fact]
    public async Task NewMachine_BackupIsHeldBack_AndRestoreFetchesFromTheRemote()
    {
        var ids = await CreateDistinctMemoriesAsync(4);

        Assert.True((await BackupAsync()).Ok);
        await BecomeNewMachineAsync(ids);

        var held = await BackupAsync();
        Assert.False(held.Ok);
        var pending = Assert.Single(held.PendingDeletions!);
        Assert.Equal(("memories", 4, 4), (pending.Kind, pending.Existing, pending.Deleted));
        Assert.Equal(1, await CommitCountAsync());

        DeleteDirectory(await GetMirrorDirectoryAsync());
        var restored = await RestoreAsync(prune: false, confirm: false);
        Assert.True(restored.Ok, restored.Error);
        Assert.Equal(4, restored.Imported["memories"]);

        var after = await BackupAsync();
        Assert.True(after.Ok, after.Error);
        Assert.Equal(4, after.Counts["memories"]);
    }

    [Fact]
    public async Task Backup_ConfirmedDeletionsArePushed()
    {
        var ids = await CreateDistinctMemoriesAsync(3);

        Assert.True((await BackupAsync()).Ok);
        foreach (var id in ids)
        {
            (await _client!.DeleteAsync($"/api/global/memories/{id}")).EnsureSuccessStatusCode();
        }

        Assert.False((await BackupAsync()).Ok);
        var response = await _client!.PostAsJsonAsync("/api/data-backup/backup", new { confirmDeletions = true }, WebJson);
        var confirmed = (await response.Content.ReadFromJsonAsync<SyncReport>(WebJson))!;

        Assert.True(confirmed.Ok, confirmed.Error);
        Assert.Equal(3, confirmed.Deleted);
        Assert.Equal(2, await CommitCountAsync());
    }

    [Fact]
    public async Task Restore_UnreachableRemote_FailsInsteadOfReportingSuccess()
    {
        await CreateGlobalMemory("Global fact.");
        Assert.True((await BackupAsync()).Ok);
        Directory.Move(_remote, _remote + ".gone");

        var report = await RestoreAsync(prune: true, confirm: true);

        Assert.False(report.Ok);
        Assert.Contains("Nothing was restored", report.Error);
        Assert.Equal(0, report.Pruned["memories"]);
    }

    public async Task DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
        }
    }

    public void Dispose()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            _app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        try
        {
            if (Directory.Exists(_workRoot))
            {
                Directory.Delete(_workRoot, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"test cleanup: could not delete {_workRoot}: {ex.Message}");
        }
    }

    /// <summary>Unrelated texts: a save folds a near-duplicate into the memory it resembles.</summary>
    private async Task<List<string>> CreateDistinctMemoriesAsync(int count)
    {
        string[] texts =
        [
            "Postgres listens on port 5433.",
            "Deploys happen every Tuesday morning.",
            "Prefer tabs over spaces in Makefiles.",
            "The printer is called Gutenberg.",
        ];
        var ids = new List<string>();
        foreach (var text in texts.Take(count))
        {
            ids.Add(await CreateGlobalMemory(text));
        }

        Assert.Equal(count, ids.Distinct().Count());
        return ids;
    }

    /// <summary>The state of a machine that has the settings but no data and no mirror yet.</summary>
    private async Task BecomeNewMachineAsync(IEnumerable<string> memoryIds)
    {
        foreach (var id in memoryIds)
        {
            (await _client!.DeleteAsync($"/api/global/memories/{id}")).EnsureSuccessStatusCode();
        }

        DeleteDirectory(await GetMirrorDirectoryAsync());
    }

    private static void DeleteDirectory(string directory)
    {
        // Git marks its objects read-only, which blocks a delete on Windows.
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(directory, recursive: true);
    }

    private async Task<string> CreateModule(string name)
    {
        var response = await _client!.PostAsJsonAsync("/api/apiker/modules", new { name }, WebJson);
        response.EnsureSuccessStatusCode();
        var module = await response.Content.ReadFromJsonAsync<JsonElement>(WebJson);
        return module.GetProperty("id").GetString()!;
    }

    private async Task<string> CreateGlobalMemory(string content)
    {
        var response = await _client!.PostAsJsonAsync(
            "/api/global/memories/",
            new { type = "Fact", content },
            WebJson);
        response.EnsureSuccessStatusCode();
        var memory = await response.Content.ReadFromJsonAsync<JsonElement>(WebJson);
        return memory.GetProperty("id").GetString()!;
    }

    private async Task<SyncReport> BackupAsync()
    {
        var response = await _client!.PostAsync("/api/data-backup/backup", null);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SyncReport>(WebJson))!;
    }

    private async Task<RestoreReport> RestoreAsync(bool prune, bool confirm)
    {
        var response = await _client!.PostAsJsonAsync(
            "/api/data-backup/restore",
            new { prune, confirmPrune = confirm },
            WebJson);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RestoreReport>(WebJson))!;
    }

    private async Task<string> GetMirrorDirectoryAsync()
    {
        var view = await _client!.GetFromJsonAsync<JsonElement>("/api/data-backup/config", WebJson);
        return view.GetProperty("mirrorDirectory").GetString()!;
    }

    private async Task<int> CommitCountAsync()
    {
        var count = await GitOutputAsync(_remote, "rev-list", "--count", "HEAD");
        return int.TryParse(count, out var parsed) ? parsed : 0;
    }

    private static async Task GitAsync(string workingDirectory, params string[] arguments)
    {
        var result = await Cli.Wrap("git")
            .WithArguments(arguments)
            .WithEnvironmentVariables(environment => environment.ClearInheritedGitRepository())
            .WithWorkingDirectory(workingDirectory)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();

        Assert.True(
            result.ExitCode == 0,
            $"git {string.Join(' ', arguments)} failed ({result.ExitCode}): {result.StandardError}");
    }

    private static async Task<string> GitOutputAsync(string workingDirectory, params string[] arguments)
    {
        var result = await Cli.Wrap("git")
            .WithArguments(arguments)
            .WithEnvironmentVariables(environment => environment.ClearInheritedGitRepository())
            .WithWorkingDirectory(workingDirectory)
            .WithValidation(CommandResultValidation.None)
            .ExecuteBufferedAsync();

        return result.ExitCode == 0 ? result.StandardOutput.Trim() : "";
    }

    private sealed record SyncReport(
        bool Ok,
        bool Changed,
        int Written,
        int Deleted,
        Dictionary<string, int> Counts,
        string? HeadHash,
        string? Error,
        List<PendingDeletion>? PendingDeletions);

    private sealed record PendingDeletion(
        string Kind,
        int Existing,
        int Deleted);

    private sealed record RestoreReport(
        bool Ok,
        string? Error,
        Dictionary<string, int> Imported,
        Dictionary<string, int> Pruned,
        List<ConflictEntry> Conflicts,
        List<string> Errors,
        int Identical);

    private sealed record ConflictEntry(
        string Kind,
        string Id,
        string Label);

    private sealed record GitCommit(
        string Hash,
        string Subject,
        string Author,
        DateTimeOffset CommittedAt);
}
