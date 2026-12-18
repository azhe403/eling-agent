using System.Net;
using System.Text;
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
        DateTimeOffset? startedAt = null,
        string command = "echo hi",
        string workingDirectory = ".",
        string? tag = null)
    {
        var record = new ShellJobRecord
        {
            Id = id,
            Command = command,
            WorkingDirectory = workingDirectory,
            Tag = tag,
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

    private void EnableShell()
        => _app!.Services.GetRequiredService<ShellConfigStore>().Update(config => config with { Enabled = true });

    private string WorkspaceRoot()
        => _app!.Services.GetRequiredService<ShellSessionRoot>().Root;

    [Fact]
    public async Task List_Empty()
    {
        var response = await _client!.GetAsync("/api/shell/jobs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var jobs = Parse(await response.Content.ReadAsStringAsync());
        Assert.Empty(jobs.EnumerateArray());
    }

    [Fact]
    public async Task List_IsOrderedByTheServer_AndFallsBackOnUnknownValues()
    {
        Seed("old", ShellJobStatus.Stopped, startedAt: DateTimeOffset.UtcNow.AddHours(-2));
        Seed("new", ShellJobStatus.Stopped, startedAt: DateTimeOffset.UtcNow);

        async Task<string[]> IdsAsync(string query)
        {
            var response = await _client!.GetAsync($"/api/shell/jobs{query}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return [.. Parse(await response.Content.ReadAsStringAsync()).EnumerateArray().Select(job => job.GetProperty("id").GetString()!)];
        }

        // Same command on both rows, so the default (name) falls to the id tie-break.
        Assert.Equal(["new", "old"], await IdsAsync("?sort=started&order=asc"));
        Assert.Equal(["old", "new"], await IdsAsync("?sort=started&order=desc"));
        Assert.Equal(await IdsAsync(""), await IdsAsync("?sort=pid&order=sideways"));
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
    public async Task Stop_TerminatesGrandchildren_NotJustTheRecordedRoot()
    {
        EnableShell();
        var root = WorkspaceRoot();
        var childPidFile = Path.Combine(root, $"grandchild-{Guid.NewGuid():N}.pid");
        // The recorded root is the cmd wrapper; the long child is a grandchild.
        var command = OperatingSystem.IsWindows()
            ? $"powershell -NoProfile -Command \"$p = Start-Process ping -ArgumentList '-n','60','127.0.0.1' -PassThru -WindowStyle Hidden; $p.Id | Set-Content '{childPidFile}'; Start-Sleep 60\""
            : $"sh -c 'sleep 60 & echo $! > \"{childPidFile}\"; wait'";

        var launcher = _app!.Services.GetRequiredService<ShellJobLauncher>();
        var record = launcher.Start(command, root);
        var childPid = 0;
        try
        {
            Assert.True(
                WaitFor(
                    () => File.Exists(childPidFile)
                        && int.TryParse(File.ReadAllText(childPidFile).Trim(), out childPid),
                    TimeSpan.FromSeconds(20)));

            var response = await _client!.PostAsync($"/api/shell/jobs/{record.Id}/stop", content: null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(
                WaitFor(
                    () =>
                    {
                        try
                        {
                            return System.Diagnostics.Process.GetProcessById(childPid).HasExited;
                        }
                        catch (ArgumentException)
                        {
                            return true;
                        }
                    },
                    TimeSpan.FromSeconds(10)),
                $"the grandchild {childPid} survived the stop of {record.Id}");
        }
        finally
        {
            try
            {
                if (childPid > 0)
                {
                    using var process = System.Diagnostics.Process.GetProcessById(childPid);
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (ArgumentException ex)
            {
                TestLogs.Log("shell endpoint test cleanup: grandchild already gone", ex);
            }
        }
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return condition();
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

    private async Task<(HttpResponseMessage Response, StreamReader Reader)> OpenStreamAsync(string id, CancellationToken ct)
    {
        var response = await _client!.GetAsync(
            $"/api/shell/jobs/{id}/stream?tail=50", HttpCompletionOption.ResponseHeadersRead, ct);
        return (response, new StreamReader(await response.Content.ReadAsStreamAsync(ct)));
    }

    /// <summary>The next <c>data:</c> payload, with the SSE event name when it has one.</summary>
    private static async Task<(string Event, JsonElement Data)> NextFrameAsync(StreamReader reader, CancellationToken ct)
    {
        var name = "message";
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                name = line[7..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal) && line.Length > 6 && line[6] == '{')
            {
                return (name, Parse(line[6..]));
            }
        }

        throw new InvalidOperationException("The stream closed before the next frame.");
    }

    private static string[] LinesOf(JsonElement frame)
        => [.. frame.GetProperty("lines").EnumerateArray().Select(line => line.GetString()!)];

    [Fact]
    public async Task Stream_UnknownJob_Is404()
    {
        var response = await _client!.GetAsync("/api/shell/jobs/missing/stream");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Stream_RunningJob_SendsBacklogThenNewLinesThenEnds()
    {
        using var child = new LongChild();
        var record = Seed("live", ShellJobStatus.Running, child.Pid);
        File.WriteAllText(record.LogPath, "one\ntwo\n");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var (response, reader) = await OpenStreamAsync("live", cts.Token);
        using var _ = response;
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-transform", response.Headers.CacheControl?.ToString());

        var backlog = (await NextFrameAsync(reader, cts.Token)).Data;
        Assert.True(backlog.GetProperty("reset").GetBoolean());
        Assert.Equal(["one", "two"], LinesOf(backlog));

        File.AppendAllText(record.LogPath, "three\nfour\n");
        var more = (await NextFrameAsync(reader, cts.Token)).Data;
        Assert.False(more.GetProperty("reset").GetBoolean());
        Assert.Equal(["three", "four"], LinesOf(more));

        _store!.Update("live", job => job with { Status = ShellJobStatus.Exited, FinishedAt = DateTimeOffset.UtcNow, ExitCode = 0 });
        var end = await NextFrameAsync(reader, cts.Token);
        Assert.Equal("end", end.Event);
        Assert.Equal("Exited", end.Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stream_HoldsBackAnUnfinishedLineUntilItIsComplete()
    {
        using var child = new LongChild();
        var record = Seed("partial", ShellJobStatus.Running, child.Pid);
        File.WriteAllText(record.LogPath, "done\nhalf");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var (response, reader) = await OpenStreamAsync("partial", cts.Token);
        using var _ = response;
        Assert.Equal(["done"], LinesOf((await NextFrameAsync(reader, cts.Token)).Data));

        File.AppendAllText(record.LogPath, "-way\n");
        Assert.Equal(["half-way"], LinesOf((await NextFrameAsync(reader, cts.Token)).Data));
    }

    [Fact]
    public async Task Stream_FinishedJob_SendsItsLogAndEndsAtOnce()
    {
        var record = Seed("over", ShellJobStatus.Exited);
        File.WriteAllText(record.LogPath, "a\nb\n");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var (response, reader) = await OpenStreamAsync("over", cts.Token);
        using var _ = response;

        Assert.Equal(["a", "b"], LinesOf((await NextFrameAsync(reader, cts.Token)).Data));
        Assert.Equal("end", (await NextFrameAsync(reader, cts.Token)).Event);
    }

    [Fact]
    public async Task Stream_JobForgottenMidStream_EndsInsteadOfFailing()
    {
        var record = Seed("gone", ShellJobStatus.Stopped);
        File.WriteAllText(record.LogPath, "x\n");
        using var child = new LongChild();
        _store!.Update("gone", job => job with { Status = ShellJobStatus.Running, Pid = child.Pid, ProcessStartTicks = ShellProcessProbe.ReadStartTicks(child.Pid), FinishedAt = null });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var (response, reader) = await OpenStreamAsync("gone", cts.Token);
        using var _ = response;
        await NextFrameAsync(reader, cts.Token);

        _store.Update("gone", job => job with { Status = ShellJobStatus.Stopped, FinishedAt = DateTimeOffset.UtcNow });
        _store.Forget("gone");

        Assert.Equal("end", (await NextFrameAsync(reader, cts.Token)).Event);
    }

    [Fact]
    public async Task CreateRoute_DoesNotExist()
    {
        var response = await _client!.PostAsync("/api/shell/jobs", new StringContent("{}"));

        Assert.True(
            response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
            $"POST /api/shell/jobs answered {response.StatusCode}; there must be no create route.");
    }

    [Fact]
    public async Task Restart_UnknownId_Is404()
    {
        EnableShell();
        var response = await _client!.PostAsync("/api/shell/jobs/does-not-exist/restart", content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Restart_RunningJob_StopsItFirstThenStartsANewOne()
    {
        EnableShell();
        using var child = new LongChild();
        Seed("running", ShellJobStatus.Running, child.Pid, workingDirectory: WorkspaceRoot());

        var response = await _client!.PostAsync("/api/shell/jobs/running/restart", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var old = _store!.Get("running")!;
        Assert.Equal(ShellJobStatus.Stopped, old.Status);
        Assert.Equal("restarted", old.StopReason);
        Assert.Equal(2, _store.List().Count);
        var created = Parse(await response.Content.ReadAsStringAsync());
        Assert.NotEqual("running", created.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Restart_StoppedJob_Is200_ReusesStoredCommandAndWorkingDirectory_NewId_OldUnchanged()
    {
        EnableShell();
        var root = WorkspaceRoot();
        var old = Seed("old", ShellJobStatus.Stopped, workingDirectory: root);
        var oldCommand = old.Command;
        var oldWorkingDirectory = old.WorkingDirectory;
        var oldStatus = old.Status;

        var response = await _client!.PostAsync("/api/shell/jobs/old/restart", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = Parse(await response.Content.ReadAsStringAsync());
        var newId = created.GetProperty("id").GetString();
        Assert.False(string.IsNullOrEmpty(newId));
        Assert.NotEqual("old", newId);
        Assert.Equal(oldCommand, created.GetProperty("command").GetString());
        Assert.Equal(root, created.GetProperty("workingDirectory").GetString());

        var stillOld = _store!.Get("old")!;
        Assert.Equal("old", stillOld.Id);
        Assert.Equal(oldCommand, stillOld.Command);
        Assert.Equal(oldWorkingDirectory, stillOld.WorkingDirectory);
        Assert.Equal(oldStatus, stillOld.Status);
        Assert.Equal(2, _store.List().Count);
    }

    [Fact]
    public async Task Restart_ShellDisabled_Is503_NoNewRecord()
    {
        Seed("stopped", ShellJobStatus.Stopped, workingDirectory: WorkspaceRoot());

        var response = await _client!.PostAsync("/api/shell/jobs/stopped/restart", content: null);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("shell_disabled", body.GetProperty("code").GetString());
        Assert.Single(_store!.List());
    }

    [Fact]
    public async Task Restart_BlockedCommandPolicy_IsCommandBlocked_NoNewRecord()
    {
        EnableShell();
        _app!.Services.GetRequiredService<ShellConfigStore>().Update(config => config with
        {
            BlockedCommands = [new Eling.Core.Shell.BlockedCommandRule { Pattern = "echo" }]
        });
        Seed("stopped", ShellJobStatus.Stopped, workingDirectory: WorkspaceRoot());

        var response = await _client!.PostAsync("/api/shell/jobs/stopped/restart", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("command_blocked", body.GetProperty("code").GetString());
        Assert.Single(_store!.List());
    }

    [Fact]
    public async Task Restart_GuardrailViolation_IsGuardrailViolation_NoNewRecord()
    {
        EnableShell();
        Seed("stopped", ShellJobStatus.Stopped, command: "rm -rf /", workingDirectory: WorkspaceRoot());

        var response = await _client!.PostAsync("/api/shell/jobs/stopped/restart", content: null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("guardrail_violation", body.GetProperty("code").GetString());
        Assert.Single(_store!.List());
    }

    [Fact]
    public async Task Restart_WorkingDirectoryNoLongerExists_IsNotFound_NoNewRecord()
    {
        EnableShell();
        var missing = Path.Combine(WorkspaceRoot(), "no-such-directory-" + Guid.NewGuid().ToString("N"));
        Seed("stopped", ShellJobStatus.Stopped, workingDirectory: missing);

        var response = await _client!.PostAsync("/api/shell/jobs/stopped/restart", content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("not_found", body.GetProperty("code").GetString());
        Assert.Single(_store!.List());
    }

    [Fact]
    public async Task Restart_JobFromAnotherWorkspace_IsNotRefusedForItsDirectory()
    {
        // The job was started from a session rooted elsewhere, so the dashboard's
        // own root says nothing about whether it may run again: the directory
        // boundary is not rechecked on a restart.
        EnableShell();
        var outside = Directory.GetParent(WorkspaceRoot())?.FullName ?? WorkspaceRoot();
        Seed("elsewhere", ShellJobStatus.Stopped, workingDirectory: outside);

        var response = await _client!.PostAsync("/api/shell/jobs/elsewhere/restart", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(outside, created.GetProperty("workingDirectory").GetString());
        Assert.NotEqual("elsewhere", created.GetProperty("id").GetString());
        Assert.Equal(2, _store!.List().Count);
    }

    [Fact]
    public async Task Restart_ReusesTheStoredEnvironment_AndTheAnswerDoesNotEchoIt()
    {
        EnableShell();
        var command = OperatingSystem.IsWindows() ? "echo %ELING_RESTART_ENV%" : "echo $ELING_RESTART_ENV";
        Seed("with-env", ShellJobStatus.Stopped, workingDirectory: WorkspaceRoot(), command: command, tag: "carried");
        _store!.SaveEnvironment("with-env", new Dictionary<string, string> { ["ELING_RESTART_ENV"] = "restart-env-9" });

        var response = await _client!.PostAsync("/api/shell/jobs/with-env/restart", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("restart-env-9", body);
        var created = Parse(body);
        Assert.Equal("carried", created.GetProperty("tag").GetString());
        var newId = created.GetProperty("id").GetString()!;

        var logPath = Path.Combine(_store.JobDirectory, $"{newId}.log");
        var text = "";
        for (var attempt = 0; attempt < 50 && !text.Contains("restart-env-9"); attempt++)
        {
            await Task.Delay(100);
            if (File.Exists(logPath))
            {
                using var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                text = await reader.ReadToEndAsync();
            }
        }

        Assert.Contains("restart-env-9", text);
    }

    [Fact]
    public async Task Restart_InheritsPolicyTagEnvironmentAndWorkingDirectory()
    {
        EnableShell();
        var root = WorkspaceRoot();
        Seed("inherit", ShellJobStatus.Exited, workingDirectory: root, tag: "carried");
        // A manual stop keeps the test app's supervisor from restarting it
        // while the request runs; the policy value is what this test reads.
        _store!.Update("inherit", record => record with
        {
            RestartPolicy = ShellJobRestartPolicy.UnlessStopped,
            StopReason = "stopped-by-user"
        });
        _store.SaveEnvironment("inherit", new Dictionary<string, string> { ["ELING_INHERIT"] = "yes" });

        var response = await _client!.PostAsync("/api/shell/jobs/inherit/restart", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var created = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("UnlessStopped", created.GetProperty("restartPolicy").GetString());
        Assert.Equal("carried", created.GetProperty("tag").GetString());
        Assert.Equal(root, created.GetProperty("workingDirectory").GetString());
        var newId = created.GetProperty("id").GetString()!;
        Assert.Equal("yes", _store.ReadEnvironment(newId)["ELING_INHERIT"]);
    }

    [Fact]
    public async Task Forget_RemovesTheStoredEnvironmentFile()
    {
        Seed("env-gone", ShellJobStatus.Stopped);
        _store!.SaveEnvironment("env-gone", new Dictionary<string, string> { ["ELING_RESTART_ENV"] = "gone" });
        var path = Path.Combine(_store.JobDirectory, "env-gone.env.json");
        Assert.True(File.Exists(path));

        var response = await _client!.DeleteAsync("/api/shell/jobs/env-gone");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Restart_InvalidArgument_Is400_NoNewRecord()
    {
        EnableShell();
        Seed("stopped", ShellJobStatus.Stopped, command: "", workingDirectory: WorkspaceRoot());

        var response = await _client!.PostAsync("/api/shell/jobs/stopped/restart", content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_argument", body.GetProperty("code").GetString());
        Assert.Single(_store!.List());
    }

    [Fact]
    public async Task Policy_SetThenGetItBack()
    {
        using var child = new LongChild();
        Seed("policy", ShellJobStatus.Running, child.Pid);

        var response = await _client!.PutAsync(
            "/api/shell/jobs/policy/policy",
            new StringContent("{\"policy\":\"Always\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Always", body.GetProperty("restartPolicy").GetString());
        Assert.Equal("Running", body.GetProperty("status").GetString());

        // Reading stays on the existing record route; the policy rides it.
        var read = await _client.GetAsync("/api/shell/jobs/policy");
        read.EnsureSuccessStatusCode();
        Assert.Equal("Always", Parse(await read.Content.ReadAsStringAsync()).GetProperty("restartPolicy").GetString());
    }

    [Fact]
    public async Task Policy_CanBeChangedOnAStoppedJob()
    {
        // Exit code 0 keeps the supervisor from acting on OnFailure during the test.
        var record = Seed("stopped-policy", ShellJobStatus.Exited);
        _store!.Update(record.Id, current => current with { ExitCode = 0 });

        var onFailure = await _client!.PutAsync(
            "/api/shell/jobs/stopped-policy/policy",
            new StringContent("{\"policy\":\"onfailure\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, onFailure.StatusCode);

        var off = await _client.PutAsync(
            "/api/shell/jobs/stopped-policy/policy",
            new StringContent("{\"policy\":\"Off\"}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal("Off", Parse(await off.Content.ReadAsStringAsync()).GetProperty("restartPolicy").GetString());
    }

    [Fact]
    public async Task Policy_UnknownId_Is404()
    {
        var response = await _client!.PutAsync(
            "/api/shell/jobs/does-not-exist/policy",
            new StringContent("{\"policy\":\"Always\"}", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Policy_InvalidValue_Is400()
    {
        var record = Seed("bad-policy", ShellJobStatus.Stopped);

        // Names only: numerics and combined names would slip through Enum.TryParse.
        foreach (var bad in new[] { "Sometimes", "1", "Off,Always", "" })
        {
            var response = await _client!.PutAsync(
                "/api/shell/jobs/bad-policy/policy",
                new StringContent($"{{\"policy\":\"{bad}\"}}", Encoding.UTF8, "application/json"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.Equal(ShellJobRestartPolicy.Off, _store!.Get(record.Id)!.RestartPolicy);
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
