using System.Net;
using System.Text.Json;
using CliWrap;
using Eling.Backend.Bootstrap;
using Eling.Backend.Shell;
using Eling.Core.Shell;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Eling.Backend.Tests;

/// <summary>
/// The dashboard's read/stop surface over the same file-backed registry the
/// MCP tools use. There is deliberately no create route.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class ShellJobEndpointTests : IAsyncLifetime, IDisposable
{
    private WebApplication? _app;
    private HttpClient? _client;
    private ShellJobStore? _store;

    public async Task InitializeAsync()
    {
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        _app = TestAppBuilder.CreateSelfContained(dashboardPort: port);
        await _app.StartAsync();
        _client = new HttpClient(new EnvelopeTestHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}")
        };
        _store = _app.Services.GetRequiredService<ShellJobStore>();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private ShellJobRecord Seed(
        string id,
        ShellJobStatus status,
        int pid = 0,
        DateTimeOffset? startedAt = null)
    {
        var record = new ShellJobRecord
        {
            Id = id,
            Command = "echo hi",
            WorkingDirectory = ".",
            Pid = pid,
            ProcessStartTicks = pid > 0 ? ShellProcessProbe.ReadStartTicks(pid) : 0,
            Status = status,
            StartedAt = startedAt ?? DateTimeOffset.UtcNow,
            FinishedAt = status == ShellJobStatus.Running ? null : DateTimeOffset.UtcNow,
            LogPath = Path.Combine(_store!.JobDirectory, $"{id}.log"),
            ExitCodePath = Path.Combine(_store.JobDirectory, $"{id}.exit")
        };
        _store.Add(record);
        return record;
    }

    [Fact]
    public async Task List_Empty()
    {
        var response = await _client!.GetAsync("/api/shell/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var jobs = Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(jobs.EnumerateArray());
    }

    [Fact]
    public async Task Get_UnknownId_Is404()
    {
        var response = await _client!.GetAsync("/api/shell/jobs/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Tail_ClampsAndReturnsLines()
    {
        var record = Seed("tail", ShellJobStatus.Stopped);
        File.WriteAllLines(record.LogPath, ["one", "two", "three"]);

        var response = await _client!.GetAsync("/api/shell/jobs/tail/log?tail=2&maxBytes=1024");

        response.EnsureSuccessStatusCode();
        var result = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(["two", "three"], result.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        Assert.True(result.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task Stop_RunningJob_ReturnsStopped()
    {
        using var child = new LongChild();
        Seed("stop", ShellJobStatus.Running, child.Pid);

        var response = await _client!.PostAsync("/api/shell/jobs/stop/stop", content: null);

        response.EnsureSuccessStatusCode();
        var result = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Stopped", result.GetProperty("status").GetString());
        Assert.Equal("stopped-by-user", result.GetProperty("stopReason").GetString());
    }

    [Fact]
    public async Task Stop_FinishedJob_Is409()
    {
        Seed("finished", ShellJobStatus.Stopped);

        var response = await _client!.PostAsync("/api/shell/jobs/finished/stop", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Forget_RunningJob_Is409()
    {
        Seed("running", ShellJobStatus.Running, Environment.ProcessId);

        var response = await _client!.DeleteAsync("/api/shell/jobs/running");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Forget_FinishedJob_DeletesRecordAndFiles()
    {
        var record = Seed("forgotten", ShellJobStatus.Stopped);
        File.WriteAllText(record.LogPath, "done");

        var response = await _client!.DeleteAsync("/api/shell/jobs/forgotten");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Null(_store!.Get("forgotten"));
        Assert.False(File.Exists(record.LogPath));
    }

    [Fact]
    public async Task InvalidTail_Is400()
    {
        var response = await _client!.GetAsync("/api/shell/jobs/any/log?tail=0");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateRoute_DoesNotExist()
    {
        var response = await _client!.PostAsync("/api/shell/jobs", new StringContent("{}"));

        Assert.True(
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
            $"POST /api/shell/jobs answered {response.StatusCode}; there must be no create route.");
    }

    public async Task DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    public void Dispose() => _client?.Dispose();

    /// <summary>A real child so the Stop route exercises whole-tree termination.</summary>
    private sealed class LongChild : IDisposable
    {
        private readonly CommandTask<CommandResult> _task;

        public LongChild()
        {
            var pid = 0;
            var command = OperatingSystem.IsWindows()
                ? Cli.Wrap("ping").WithArguments(["-n", "30", "127.0.0.1"])
                : Cli.Wrap("/bin/sh").WithArguments(["-c", "sleep 30"]);
            _task = command
                .WithStandardOutputPipe(PipeTarget.ToDelegate(_ => { }))
                .WithStandardErrorPipe(PipeTarget.ToDelegate(_ => { }))
                .WithValidation(CommandResultValidation.None)
                .ExecuteAsync(startInfo => startInfo.CreateNoWindow = true, process => pid = process.Id);
            Pid = pid;
        }

        public int Pid { get; }

        public void Dispose()
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(Pid);
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(TimeSpan.FromSeconds(5));
                }
            }
            catch (ArgumentException ex)
            {
                TestLogs.Log("shell endpoint test cleanup: child already exited", ex);
            }

            _ = _task;
        }
    }
}
