using System.Text.Json;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Shell;
using Eling.Core.Scope;
using Eling.Core.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Shell;

/// <summary>
/// The merged <c>shell</c> entry runs both modes through the same gates:
/// foreground returns the command result, background creates a registry job.
/// The old names' behaviour stays covered by ShellToolsTests and
/// ShellJobToolTests; the registration tests pin that they still exist.
/// </summary>
public sealed class ShellToolFacadeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"eling-shell-facade-{Guid.NewGuid():N}");
    private readonly string _workspace;
    private readonly ShellConfigStore _configStore;
    private readonly ShellJobStore _jobStore;
    private readonly ShellTool _tool;

    public ShellToolFacadeTests()
    {
        _workspace = Path.Combine(_root, "workspace");
        Directory.CreateDirectory(_workspace);
        var scope = new UserScope(_root);
        var session = new ShellSessionRoot(_workspace);
        _configStore = new ShellConfigStore(scope, NullLogger<ShellConfigStore>.Instance);
        var guard = new ShellGuard(_configStore, session, NullLogger<ShellGuard>.Instance);
        var probe = new ShellProcessProbe();
        _jobStore = new ShellJobStore(scope, probe, NullLogger<ShellJobStore>.Instance);
        var launcher = new ShellJobLauncher(_jobStore, NullLogger<ShellJobLauncher>.Instance);
        _tool = new ShellTool(
            _configStore,
            NullLogger<ShellTools>.Instance,
            NullLogger<ShellJobTools>.Instance,
            session,
            guard,
            launcher,
            _jobStore,
            probe);
    }

    private void Enable() => _configStore.Update(config => config with { Enabled = true });

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public async Task Foreground_RunsTheCommand_AndSaysSoInMode()
    {
        Enable();

        var result = Parse(await _tool.RunAsync("echo facade-hello", "A quick command."));

        Assert.Equal("foreground", result.GetProperty("mode").GetString());
        Assert.Equal(0, result.GetProperty("exitCode").GetInt32());
        Assert.Contains("facade-hello", result.GetProperty("standardOutput").GetString());
    }

    [Fact]
    public async Task Background_CreatesAJobInTheRegistry_AndSaysSoInMode()
    {
        Enable();
        var command = OperatingSystem.IsWindows() ? "ping -n 30 127.0.0.1 >nul" : "sleep 30";

        var result = Parse(await _tool.RunAsync(command, "A long job.", background: true, tag: "facade"));

        Assert.Equal("background", result.GetProperty("mode").GetString());
        var jobId = result.GetProperty("jobId").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(jobId));
        Assert.True(result.GetProperty("pid").GetInt32() > 0);
        var record = _jobStore.Get(jobId);
        Assert.NotNull(record);
        Assert.Equal("facade", record!.Tag);
    }

    [Fact]
    public async Task Foreground_Refusal_KeepsItsCode_AndSaysWhichModeItWas()
    {
        // The store is still on its template, so the tool is disabled.
        var result = Parse(await _tool.RunAsync("echo hi", "A quick command."));

        Assert.Equal("foreground", result.GetProperty("mode").GetString());
        Assert.Equal("shell_disabled", result.GetProperty("code").GetString());
    }

    public void Dispose()
    {
        foreach (var record in _jobStore.List())
        {
            if (record.Status != ShellJobStatus.Running || record.Pid <= 0)
            {
                continue;
            }

            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(record.Pid);
                process.Kill(entireProcessTree: true);
                process.WaitForExit(TimeSpan.FromSeconds(5));
            }
            catch (ArgumentException ex)
            {
                // Already gone.
                TestLogs.Log("shell facade test cleanup: child already exited", ex);
            }
        }

        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException ex)
        {
            TestLogs.Log("shell facade test cleanup: temp root still locked, leaving it", ex);
        }
    }
}
