using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Shell;
using Eling.Backend.Tools;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

public sealed class ShellJobToolTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-jobtools-{Guid.NewGuid():N}");
    private readonly string _workspace;
    private readonly ShellConfigStore _configStore;
    private readonly ShellJobStore _jobStore;
    private readonly FakeProbe _probe;
    private readonly ShellJobTools _tools;

    public ShellJobToolTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        var scope = new UserScope(_root);
        var session = new ShellSessionRoot(_workspace);
        _configStore = new ShellConfigStore(scope, NullLogger<ShellConfigStore>.Instance);
        var guard = new ShellGuard(_configStore, session, NullLogger<ShellGuard>.Instance);
        _probe = new FakeProbe();
        _jobStore = new ShellJobStore(scope, _probe, NullLogger<ShellJobStore>.Instance);
        var launcher = new ShellJobLauncher(_jobStore, NullLogger<ShellJobLauncher>.Instance);
        _tools = new ShellJobTools(guard, launcher, _jobStore, _probe, _configStore, NullLogger<ShellJobTools>.Instance);
    }

    private void Enable(params string[] blocked)
        => _configStore.Update(config => config with
        {
            Enabled = true,
            BlockedCommands = blocked.Select(pattern => new BlockedCommandRule { Pattern = pattern }).ToList()
        });

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Code(string json) => Parse(json).GetProperty("code").GetString() ?? "";

    private static string LongRunningCommand => OperatingSystem.IsWindows()
        ? "ping -n 30 127.0.0.1 >nul"
        : "sleep 30";

    [Fact]
    public async Task Start_ReturnsJobIdAndPid()
    {
        Enable();

        var result = Parse(await _tools.StartAsync(LongRunningCommand, "A long-running job.", "."));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(result.GetProperty("jobId").GetString()));
        Assert.True(result.GetProperty("pid").GetInt32() > 0);
        Assert.Equal("Running", result.GetProperty("status").GetString());
        // Without readyPort the answer keeps exactly its old shape.
        Assert.False(result.TryGetProperty("readiness", out _));
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    [Fact]
    public async Task Start_WithReadyPort_ReturnsOnceThePortAccepts()
    {
        Enable();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var result = Parse(await _tools.StartAsync(
            LongRunningCommand, "A job.", ".", readyPort: port, readyTimeoutMs: 5000));

        var readiness = result.GetProperty("readiness");
        Assert.True(readiness.GetProperty("ready").GetBoolean());
        Assert.Equal(port, readiness.GetProperty("port").GetInt32());
        Assert.True(readiness.GetProperty("waitedMs").GetInt64() >= 0);
    }

    [Fact]
    public async Task Start_WithReadyPortTimeout_KeepsTheJobRunning()
    {
        Enable();
        var port = FreePort();

        var result = Parse(await _tools.StartAsync(
            LongRunningCommand, "A job.", ".", readyPort: port, readyTimeoutMs: 1000));

        var readiness = result.GetProperty("readiness");
        Assert.False(readiness.GetProperty("ready").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(readiness.GetProperty("error").GetString()));
        var record = _jobStore.Get(result.GetProperty("jobId").GetString()!);
        Assert.Equal(ShellJobStatus.Running, record?.Status);
    }

    [Fact]
    public async Task Start_WithHealthPathThatNeverAnswers2xx_IsNotReady()
    {
        Enable();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var result = Parse(await _tools.StartAsync(
            LongRunningCommand, "A job.", ".", readyPort: port, readyTimeoutMs: 1000, healthPath: "/health"));

        Assert.False(result.GetProperty("readiness").GetProperty("ready").GetBoolean());
        var record = _jobStore.Get(result.GetProperty("jobId").GetString()!);
        Assert.Equal(ShellJobStatus.Running, record?.Status);
    }

    [Fact]
    public async Task Start_RefusedByGuardrail()
    {
        Enable();

        var result = await _tools.StartAsync("rm -rf /", ".");

        Assert.Equal("guardrail_violation", Code(result));
    }

    [Fact]
    public async Task Start_WhenDisabled_ReturnsShellDisabled()
    {
        Enable();
        _configStore.Update(config => config with { Enabled = false });

        var result = await _tools.StartAsync("echo hi", ".");

        Assert.Equal("shell_disabled", Code(result));
    }

    [Fact]
    public async Task List_NewestFirst()
    {
        Enable();
        // Recent timestamps: the store prunes finished jobs older than 7 days on every read.
        var older = NewRecord("older", DateTimeOffset.UtcNow.AddMinutes(-10));
        var newer = NewRecord("newer", DateTimeOffset.UtcNow.AddMinutes(-5));
        _jobStore.Add(older);
        _jobStore.Add(newer);

        var result = Parse(await _tools.ListAsync());
        var jobs = result.GetProperty("jobs").EnumerateArray().ToList();

        Assert.Equal("newer", jobs[0].GetProperty("id").GetString());
        Assert.Equal("older", jobs[1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Log_ReturnsTail()
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.UtcNow.AddMinutes(-5));
        File.WriteAllLines(record.LogPath, ["one", "two", "three"]);
        _jobStore.Add(record);

        var result = Parse(await _tools.LogAsync("a", 2, 1024));

        Assert.Equal("a", result.GetProperty("jobId").GetString());
        Assert.Equal(["two", "three"], result.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
    }

    [Fact]
    public async Task Stop_TreeTerminatedAndRecordStopped()
    {
        Enable();
        var started = Parse(await _tools.StartAsync(LongRunningCommand, "A long-running job.", "."));
        var id = started.GetProperty("jobId").GetString()!;
        var pid = started.GetProperty("pid").GetInt32();
        _probe.States[pid] = ShellProcessState.Live;

        var stopped = Parse(await _tools.StopAsync(id));

        Assert.True(stopped.GetProperty("ok").GetBoolean());
        Assert.Equal("Stopped", stopped.GetProperty("status").GetString());
        Assert.Equal("stopped-by-user", stopped.GetProperty("stopReason").GetString());
    }

    [Fact]
    public async Task Stop_ReusedPid_DoesNotSignal()
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.UtcNow.AddMinutes(-5)) with
        {
            Pid = Environment.ProcessId,
            Status = ShellJobStatus.Running
        };
        _jobStore.Add(record);
        _probe.States[record.Pid] = ShellProcessState.Reused;

        var stopped = Parse(await _tools.StopAsync("a"));

        // A recycled pid must never be signalled, whatever the response shape.
        Assert.False(stopped.GetProperty("ok").GetBoolean());
        using var stillAlive = System.Diagnostics.Process.GetProcessById(Environment.ProcessId);
        Assert.False(stillAlive.HasExited);
    }

    [Fact]
    public async Task Stop_ZeroStartTicks_DoesNotSignal()
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.UtcNow.AddMinutes(-5)) with
        {
            Pid = Environment.ProcessId,
            ProcessStartTicks = 0,
            Status = ShellJobStatus.Running
        };
        _jobStore.Add(record);
        _probe.States[record.Pid] = ShellProcessState.Live;

        var stopped = Parse(await _tools.StopAsync("a"));

        Assert.False(stopped.GetProperty("ok").GetBoolean());
        using var stillAlive = System.Diagnostics.Process.GetProcessById(Environment.ProcessId);
        Assert.False(stillAlive.HasExited);
    }

    [Fact]
    public async Task UnknownJobId_ReturnsNotFound()
    {
        Enable();

        Assert.Equal("not_found", Code(await _tools.LogAsync("missing", 2, 1024)));
        Assert.Equal("not_found", Code(await _tools.StopAsync("missing")));
    }

    [Fact]
    public async Task Log_SearchesAndFollowsWithOffsets()
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.UtcNow.AddMinutes(-5));
        File.WriteAllText(record.LogPath, "error: first\nfine\n");
        _jobStore.Add(record);

        var found = Parse(await _tools.LogAsync("a", contains: "ERROR"));
        Assert.Equal(["error: first"], found.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        var offset = found.GetProperty("nextOffset").GetInt64();
        Assert.Equal(18, offset);

        File.AppendAllText(record.LogPath, "later\n");
        var next = Parse(await _tools.LogAsync("a", sinceOffset: offset));

        Assert.Equal(["later"], next.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        Assert.False(next.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(999)]
    public async Task Log_BadOffset_ReturnsInvalidArgument(long offset)
    {
        Enable();
        var record = NewRecord("a", DateTimeOffset.UtcNow.AddMinutes(-5));
        File.WriteAllText(record.LogPath, "one\n");
        _jobStore.Add(record);

        Assert.Equal("invalid_argument", Code(await _tools.LogAsync("a", sinceOffset: offset)));
    }

    [Fact]
    public async Task Start_WithEnvironment_RunsWithIt_AndTheAnswerDoesNotEchoIt()
    {
        Enable();
        var command = OperatingSystem.IsWindows() ? "echo %ELING_JOB_ENV%" : "echo $ELING_JOB_ENV";

        var started = Parse(await _tools.StartAsync(
            command,
            "Echo the environment.",
            ".",
            new Dictionary<string, string> { ["ELING_JOB_ENV"] = "job-env-7" }));
        var id = started.GetProperty("jobId").GetString()!;

        Assert.DoesNotContain("job-env-7", started.GetRawText());
        Assert.DoesNotContain("job-env-7", await _tools.ListAsync());
        Assert.Equal("job-env-7", _jobStore.ReadEnvironment(id)["ELING_JOB_ENV"]);

        var lines = "";
        for (var attempt = 0; attempt < 50 && !lines.Contains("job-env-7"); attempt++)
        {
            await Task.Delay(100);
            lines = string.Join("\n", Parse(await _tools.LogAsync(id)).GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
        }

        Assert.Contains("job-env-7", lines);
    }

    [Fact]
    public async Task Start_InvalidEnvironmentName_ReturnsInvalidArgument()
    {
        Enable();

        var result = await _tools.StartAsync("echo hi", "Echo.", ".", new Dictionary<string, string> { ["BAD-NAME"] = "x" });

        Assert.Equal("invalid_argument", Code(result));
    }

    [Fact]
    public async Task Start_WithTag_StoresAndReturnsIt()
    {
        Enable();

        var started = Parse(await _tools.StartAsync(LongRunningCommand, "Tagged job.", ".", tag: " nightly-build "));

        Assert.Equal("nightly-build", started.GetProperty("tag").GetString());
        Assert.Equal("nightly-build", _jobStore.Get(started.GetProperty("jobId").GetString()!)!.Tag);
    }

    [Fact]
    public async Task Start_TagTooLong_ReturnsInvalidArgument()
    {
        Enable();

        var result = await _tools.StartAsync("echo hi", "Echo.", ".", tag: new string('x', 65));

        Assert.Equal("invalid_argument", Code(result));
    }

    [Fact]
    public void Forget_DeletesTheStoredEnvironment()
    {
        var record = NewRecord("env-gone", DateTimeOffset.UtcNow.AddMinutes(-5));
        _jobStore.Add(record);
        _jobStore.SaveEnvironment(record.Id, new Dictionary<string, string> { ["ELING_JOB_ENV"] = "gone" });
        var path = Path.Combine(_jobStore.JobDirectory, $"{record.Id}.env.json");
        Assert.True(File.Exists(path));

        _jobStore.Forget(record.Id);

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Wait_FinishedJob_ReturnsAtOnceWithTail()
    {
        var record = NewRecord("waited", DateTimeOffset.UtcNow.AddMinutes(-5));
        File.WriteAllLines(record.LogPath, ["done line"]);
        _jobStore.Add(record);

        var result = Parse(await _tools.WaitAsync("waited", timeoutMs: 1_000));

        Assert.False(result.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Stopped", result.GetProperty("status").GetString());
        Assert.Equal(["done line"], result.GetProperty("lines").EnumerateArray().Select(line => line.GetString()));
    }

    [Fact]
    public async Task Wait_RunningJob_ReturnsWhenItFinishes()
    {
        var record = NewRecord("slow", DateTimeOffset.UtcNow.AddMinutes(-5)) with
        {
            Pid = Environment.ProcessId,
            ProcessStartTicks = ShellProcessProbe.ReadStartTicks(Environment.ProcessId),
            Status = ShellJobStatus.Running,
            FinishedAt = null
        };
        _jobStore.Add(record);
        _probe.States[record.Pid] = ShellProcessState.Live;

        var waiting = _tools.WaitAsync("slow", timeoutMs: 30_000);
        await Task.Delay(400);
        _jobStore.Update("slow", current => current with { Status = ShellJobStatus.Stopped, FinishedAt = DateTimeOffset.UtcNow });

        var result = Parse(await waiting);
        Assert.False(result.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Stopped", result.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Wait_TimesOut_LeavesTheJobRunning()
    {
        var record = NewRecord("longer", DateTimeOffset.UtcNow.AddMinutes(-5)) with
        {
            Pid = Environment.ProcessId,
            ProcessStartTicks = ShellProcessProbe.ReadStartTicks(Environment.ProcessId),
            Status = ShellJobStatus.Running,
            FinishedAt = null
        };
        _jobStore.Add(record);
        _probe.States[record.Pid] = ShellProcessState.Live;

        var result = Parse(await _tools.WaitAsync("longer", timeoutMs: 1_000));

        Assert.True(result.GetProperty("timedOut").GetBoolean());
        Assert.Equal("Running", result.GetProperty("status").GetString());
        Assert.Equal(ShellJobStatus.Running, _jobStore.Get("longer")!.Status);
    }

    [Fact]
    public async Task Wait_UnknownJob_ReturnsNotFound()
    {
        Assert.Equal("not_found", Code(await _tools.WaitAsync("missing")));
    }

    [Fact]
    public async Task SetPolicy_ChangesThePolicy_AndListShowsIt()
    {
        Enable();
        _jobStore.Add(NewRecord("policy", DateTimeOffset.UtcNow.AddMinutes(-1)));

        var result = Parse(await _tools.SetPolicyAsync("policy", "UnlessStopped"));

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal("UnlessStopped", result.GetProperty("restartPolicy").GetString());
        Assert.Equal(ShellJobRestartPolicy.UnlessStopped, _jobStore.Get("policy")!.RestartPolicy);

        var listed = Parse(await _tools.ListAsync()).GetProperty("jobs").EnumerateArray().Single();
        Assert.Equal("UnlessStopped", listed.GetProperty("restartPolicy").GetString());
    }

    [Theory]
    [InlineData("always", "Always")]
    [InlineData("ONFAILURE", "OnFailure")]
    [InlineData("  unlessstopped ", "UnlessStopped")]
    public async Task SetPolicy_NameIsCaseInsensitive(string name, string expected)
    {
        Enable();
        _jobStore.Add(NewRecord("case", DateTimeOffset.UtcNow.AddMinutes(-1)));

        var result = Parse(await _tools.SetPolicyAsync("case", name));

        Assert.Equal(expected, result.GetProperty("restartPolicy").GetString());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("2")]
    [InlineData("Always, OnFailure")]
    [InlineData("Sometimes")]
    [InlineData("")]
    public async Task SetPolicy_NumbersAndUnknownNames_ReturnInvalidArgument(string name)
    {
        Enable();
        _jobStore.Add(NewRecord("bad-name", DateTimeOffset.UtcNow.AddMinutes(-1)));

        Assert.Equal("invalid_argument", Code(await _tools.SetPolicyAsync("bad-name", name)));
        Assert.Equal(ShellJobRestartPolicy.Off, _jobStore.Get("bad-name")!.RestartPolicy);
    }

    [Fact]
    public async Task SetPolicy_UnknownJob_ReturnsNotFound()
    {
        Assert.Equal("not_found", Code(await _tools.SetPolicyAsync("missing", "Always")));
    }

    [Fact]
    public async Task SetPolicy_StartingPolicyWhenDisabled_IsRefusedAndNotStored()
    {
        _jobStore.Add(NewRecord("disabled", DateTimeOffset.UtcNow.AddMinutes(-1)));

        Assert.Equal("shell_disabled", Code(await _tools.SetPolicyAsync("disabled", "Always")));
        Assert.Equal(ShellJobRestartPolicy.Off, _jobStore.Get("disabled")!.RestartPolicy);
    }

    [Fact]
    public async Task SetPolicy_OffWhenDisabled_IsAccepted()
    {
        _jobStore.Add(NewRecord("off", DateTimeOffset.UtcNow.AddMinutes(-1)) with
        {
            RestartPolicy = ShellJobRestartPolicy.Always
        });

        var result = Parse(await _tools.SetPolicyAsync("off", "Off"));

        Assert.Equal("Off", result.GetProperty("restartPolicy").GetString());
        Assert.Equal(ShellJobRestartPolicy.Off, _jobStore.Get("off")!.RestartPolicy);
    }

    [Fact]
    public async Task SetPolicy_BlockedCommand_IsRefusedAndNotStored()
    {
        Enable("echo");
        _jobStore.Add(NewRecord("blocked", DateTimeOffset.UtcNow.AddMinutes(-1)));

        Assert.Equal("command_blocked", Code(await _tools.SetPolicyAsync("blocked", "OnFailure")));
        Assert.Equal(ShellJobRestartPolicy.Off, _jobStore.Get("blocked")!.RestartPolicy);
    }

    [Fact]
    public void Catalog_ContainsTheShellJobTools()
    {
        Assert.True(ToolCatalog.Exists("shell_job_start"));
        Assert.True(ToolCatalog.Exists("shell_job_list"));
        Assert.True(ToolCatalog.Exists("shell_job_log"));
        Assert.True(ToolCatalog.Exists("shell_job_wait"));
        Assert.True(ToolCatalog.Exists("shell_job_stop"));
        Assert.True(ToolCatalog.Exists("shell_job_set_policy"));
    }

    private ShellJobRecord NewRecord(string id, DateTimeOffset started)
        => new()
        {
            Id = id,
            Command = "echo hi",
            WorkingDirectory = _workspace,
            Pid = 4242,
            ProcessStartTicks = 100,
            Status = ShellJobStatus.Stopped,
            StartedAt = started,
            FinishedAt = started,
            LogPath = Path.Combine(_jobStore.JobDirectory, $"{id}.log"),
            ExitCodePath = Path.Combine(_jobStore.JobDirectory, $"{id}.exit")
        };

    public void Dispose()
    {
        foreach (var record in _jobStore.List())
        {
            if (record.Status == ShellJobStatus.Running && record.Pid > 0)
            {
                try
                {
                    _probe.KillTree(record.Pid);
                    using var child = System.Diagnostics.Process.GetProcessById(record.Pid);
                    child.WaitForExit(TimeSpan.FromSeconds(5));
                }
                catch (ArgumentException ex)
                {
                    TestLogs.Log("shell job tool test cleanup: child already exited", ex);
                }
            }
        }

        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }

                break;
            }
            catch (IOException ex) when (attempt < 9)
            {
                TestLogs.Log("shell job tool test cleanup: directory still locked, retrying", ex);
                Thread.Sleep(200);
            }
        }
    }

    private sealed class FakeProbe : ShellProcessProbe
    {
        public Dictionary<int, ShellProcessState> States { get; } = [];

        public override ShellProcessState Check(int pid, long expectedStartTicks)
            => expectedStartTicks <= 0
                ? ShellProcessState.Reused
                : States.TryGetValue(pid, out var state) ? state : ShellProcessState.Live;
    }
}
