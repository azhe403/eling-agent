using System.Text.Json;
using Eling.Backend.Bootstrap;
using Eling.Backend.Mcp.Tools;
using Eling.Core.Recall;

namespace Eling.Backend.Tests;

/// <summary>
/// The dashboard introduction fields on the recall envelope: the resolved
/// dashboard URL, the introduction hint, and recallAt carrying the machine's
/// local offset so the agent can tell when the local date changed.
/// </summary>
[Collection(ElingDataDirCollection.Name)]
public sealed class RecallToolDashboardHintTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "eling-recall-dashboard-" + Guid.NewGuid().ToString("N"));

    public RecallToolDashboardHintTests() => Directory.CreateDirectory(_root);

    [Fact]
    public async Task Recall_carries_dashboard_url_and_hint_from_configured_port()
    {
        var previous = Environment.GetEnvironmentVariable("ELING_DASHBOARD_PORT");
        Environment.SetEnvironmentVariable("ELING_DASHBOARD_PORT", "4417");
        try
        {
            var response = await NewTool().RecallAsync();

            Assert.Equal("http://127.0.0.1:4417", response.DashboardUrl);
            Assert.Contains("http://127.0.0.1:4417", response.DashboardHint, StringComparison.Ordinal);
            Assert.Contains("dashboard", response.DashboardHint, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ELING_DASHBOARD_PORT", previous);
        }
    }

    [Fact]
    public async Task Recall_dashboard_url_falls_back_to_the_default_port()
    {
        var previous = Environment.GetEnvironmentVariable("ELING_DASHBOARD_PORT");
        Environment.SetEnvironmentVariable("ELING_DASHBOARD_PORT", null);
        try
        {
            var response = await NewTool().RecallAsync();

            Assert.Equal($"http://127.0.0.1:{DashboardPort.Default}", response.DashboardUrl);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ELING_DASHBOARD_PORT", previous);
        }
    }

    [Fact]
    public async Task Recall_at_carries_the_machines_local_offset()
    {
        var before = DateTimeOffset.Now;
        var response = await NewTool().RecallAsync();
        var after = DateTimeOffset.Now;

        Assert.Equal(before.Offset, response.RecallAt.Offset);
        Assert.InRange(response.RecallAt, before.AddMinutes(-1), after.AddMinutes(1));
    }

    [Fact]
    public async Task Recall_serializes_the_dashboard_fields()
    {
        var response = await NewTool().RecallAsync();

        var json = JsonSerializer.Serialize(response);

        Assert.Contains("\"recallAt\":", json, StringComparison.Ordinal);
        Assert.Contains("\"dashboardUrl\":", json, StringComparison.Ordinal);
        Assert.Contains("\"dashboardHint\":", json, StringComparison.Ordinal);
    }

    private RecallTool NewTool() =>
        new(new StubRecallService(new RecallResult([], [], [], new RecallStats(0, 0, 0, 0, 0))), cwd: _root);

    private sealed class StubRecallService(RecallResult result) : IRecallService
    {
        public Task<RecallResult> RecallAsync(
            RecallContext? context,
            int recallLimit = -1,
            int recentLimit = 10,
            string? scope = null,
            CancellationToken cancellationToken = default)
            => Task.FromResult(result);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException ex)
        {
            // Best effort: a lingering temp dir must not fail the test run.
            _ = ex.Message;
        }
        catch (UnauthorizedAccessException ex)
        {
            // Best effort, same rationale.
            _ = ex.Message;
        }
    }
}
