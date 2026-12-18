using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Eling.Backend.Mcp;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Tools;

namespace Eling.Backend.Tests;

/// <summary>
/// Contract tests for the <c>port_wait</c> MCP tool: readiness of one or many
/// loopback ports, the all/any stop conditions, the bounded timeout and the
/// argument validation. Real ephemeral listeners are used so the probe path is
/// the production one.
/// </summary>
public sealed class PortWaitToolTests
{
    private static TcpListener StartListening(int port = 0)
    {
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        return listener;
    }

    private static int PortOf(TcpListener listener)
        => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>A port that was just free but is not listening now.</summary>
    private static int ClosedPort()
    {
        using var listener = StartListening();
        return PortOf(listener);
    }

    [Fact]
    public async Task All_AlreadyReady_SatisfiedImmediately()
    {
        using var a = StartListening();
        using var b = StartListening();

        var result = await new PortWaitTool().WaitAsync([PortOf(a), PortOf(b)], "all", 5000);

        Assert.True(result.Satisfied);
        Assert.All(result.Ports, entry => Assert.True(entry.Ready));
        Assert.All(result.Ports, entry => Assert.NotNull(entry.ReadyAfterMs));
    }

    [Fact]
    public async Task All_WaitsForLatePort()
    {
        using var ready = StartListening();
        var latePort = ClosedPort();
        using var late = new TcpListener(IPAddress.Loopback, latePort);
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            late.Start();
        });

        var result = await new PortWaitTool().WaitAsync([PortOf(ready), latePort], "all", 5000);

        Assert.True(result.Satisfied);
        Assert.True(result.Ports.Single(p => p.Port == latePort).Ready);
    }

    [Fact]
    public async Task Any_ReturnsWhenOneReady_OtherReportedNotReady()
    {
        var never = ClosedPort();
        using var ready = StartListening();

        var result = await new PortWaitTool().WaitAsync([never, PortOf(ready)], "any", 5000);

        Assert.True(result.Satisfied);
        Assert.False(result.Ports.Single(p => p.Port == never).Ready);
    }

    [Fact]
    public async Task Any_FirstNeverReady_SecondReadyLater()
    {
        var never = ClosedPort();
        var laterPort = ClosedPort();
        using var later = new TcpListener(IPAddress.Loopback, laterPort);
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            later.Start();
        });

        var result = await new PortWaitTool().WaitAsync([never, laterPort], "any", 5000);

        Assert.True(result.Satisfied);
        Assert.NotNull(result.Ports.Single(p => p.Port == laterPort).ReadyAfterMs);
        Assert.False(result.Ports.Single(p => p.Port == never).Ready);
    }

    [Fact]
    public async Task Timeout_ReturnsUnsatisfied_NormalResult()
    {
        var closed = ClosedPort();

        var result = await new PortWaitTool().WaitAsync([closed], "all", 300);

        Assert.False(result.Satisfied);
        Assert.True(result.ElapsedMs >= 300);
        Assert.NotNull(result.Ports.Single().LastError);
    }

    [Fact]
    public async Task Timeout_ShorterThanProbeCycle_StillReturns()
    {
        var closed = ClosedPort();
        var started = Stopwatch.StartNew();

        var result = await new PortWaitTool().WaitAsync([closed], "all", 100);

        Assert.False(result.Satisfied);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Ipv6OnlyListener_CountsReady()
    {
        if (!Socket.OSSupportsIPv6)
        {
            return;
        }

        var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var result = await new PortWaitTool().WaitAsync([port], "all", 5000);

            Assert.True(result.Satisfied);
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task DuplicatePorts_ReportedOnce()
    {
        using var listener = StartListening();
        var port = PortOf(listener);

        var result = await new PortWaitTool().WaitAsync([port, port], "all", 5000);

        Assert.Single(result.Ports);
    }

    [Fact]
    public async Task InvalidPorts_Throw()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([]));
        await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([0]));
        await Assert.ThrowsAsync<ArgumentException>(() => new PortWaitTool().WaitAsync([70000]));
    }

    [Fact]
    public async Task UnknownMode_Throws()
        => await Assert.ThrowsAsync<ArgumentException>(
            () => new PortWaitTool().WaitAsync([ClosedPort()], "nope"));

    [Fact]
    public async Task NullMode_DefaultsToAll()
    {
        using var listener = StartListening();

        var result = await new PortWaitTool().WaitAsync([PortOf(listener)], null!, 5000);

        Assert.True(result.Satisfied);
        Assert.Equal("all", result.Mode);
    }

    [Fact]
    public async Task PreCancelled_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new PortWaitTool().WaitAsync([ClosedPort()], "all", 5000, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task MidWait_Cancel_ThrowsPromptly()
    {
        var closed = ClosedPort();
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(100);
        var started = Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new PortWaitTool().WaitAsync([closed], "all", 5000, cancellationToken: cts.Token));

        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void ToolCatalog_ContainsPortWait_InDiagnosticsGroup()
        => Assert.Contains("port_wait", ToolCatalog.MembersOf(ToolCatalog.DiagnosticsGroup));

    [Fact]
    public void ServerInstructions_MentionPortWait()
        => Assert.Contains("port_wait", ServerInstructions.Default, StringComparison.Ordinal);

    /// <summary>
    /// A raw HTTP responder on loopback: every accepted connection gets one
    /// status line, optionally after a delay. Runs until the listener is
    /// stopped by the test's <c>using</c>.
    /// </summary>
    private static TcpListener StartHttpResponder(int status, int delayMs = 0)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync();
                }
                catch (Exception ex)
                {
                    TestLogs.Log("HTTP responder accept ended", ex);
                    return;
                }

                using (client)
                {
                    var stream = client.GetStream();
                    await stream.ReadAsync(new byte[2048]);
                    if (delayMs > 0)
                    {
                        await Task.Delay(delayMs);
                    }

                    var response = Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 {status} X\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(response);
                }
            }
        });
        return listener;
    }

    [Fact]
    public async Task HealthPath_200_IsReady()
    {
        using var responder = StartHttpResponder(200);

        var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 5000, "/health");

        Assert.True(result.Satisfied);
    }

    [Fact]
    public async Task HealthPath_500_NotReady_LastErrorNamesStatus()
    {
        // Two responders and mode "any": the healthy one satisfies the wait on
        // the first round, so the 500 port's last error comes from that round
        // with its full probe budget. A single port kept probing until the
        // deadline, and the final probe's near-zero budget could time out and
        // overwrite the 500 with a timeout under load.
        using var unhealthy = StartHttpResponder(500);
        using var healthy = StartHttpResponder(200);

        var result = await new PortWaitTool().WaitAsync(
            [PortOf(unhealthy), PortOf(healthy)], "any", 5000, "/health");

        Assert.True(result.Satisfied);
        var entry = result.Ports.Single(p => p.Port == PortOf(unhealthy));
        Assert.False(entry.Ready);
        Assert.Contains("500", entry.LastError);
    }

    [Fact]
    public async Task HealthPath_WithoutLeadingSlash_IsNormalized()
    {
        using var responder = StartHttpResponder(200);

        var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 5000, "health");

        Assert.True(result.Satisfied);
    }

    [Fact]
    public async Task HealthPath_SlowResponse_ReturnsAtDeadline()
    {
        using var responder = StartHttpResponder(200, delayMs: 5000);
        var started = Stopwatch.StartNew();

        var result = await new PortWaitTool().WaitAsync([PortOf(responder)], "all", 300, "/health");

        Assert.False(result.Satisfied);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(2));
    }
}
