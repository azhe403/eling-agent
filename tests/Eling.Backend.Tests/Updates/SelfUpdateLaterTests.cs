using System.Net;
using Eling.Backend.Mcp.Tools;
using Eling.Backend.Updates;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Eling.Backend.Tests.Updates;

/// <summary>
/// "Later" records today's date and nothing else: no release lookup, no download,
/// no install marker, no restart.
/// </summary>
public sealed class SelfUpdateLaterTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        $"eling-self-update-later-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            TestLogs.Log("test cleanup: delete temp dir failed", ex);
        }
    }

    [Fact]
    public async Task Later_RecordsTodayAndDownloadsNothing()
    {
        var handler = new CountingHandler();
        var scope = new UserScope(_root);
        var marker = new LastUpdateStore(scope, NullLogger<LastUpdateStore>.Instance);
        var snooze = new UpdateSnoozeStore(scope, NullLogger<UpdateSnoozeStore>.Instance);
        var tool = NewTool(handler, marker, snooze);

        var result = await tool.UpdateAsync(later: true);

        Assert.Equal(SelfUpdateStatus.Snoozed, result.Status);
        Assert.False(result.RestartRequired);
        Assert.Equal(0, handler.Calls);
        Assert.False(File.Exists(marker.FilePath));
        Assert.True(snooze.IsSnoozedToday());
    }

    [Fact]
    public async Task Later_WithoutSnoozeStore_ReportsFailedAndDownloadsNothing()
    {
        var handler = new CountingHandler();
        var marker = new LastUpdateStore(new UserScope(_root), NullLogger<LastUpdateStore>.Instance);
        var tool = NewTool(handler, marker, snooze: null);

        var result = await tool.UpdateAsync(later: true);

        Assert.Equal(SelfUpdateStatus.Failed, result.Status);
        Assert.Equal(0, handler.Calls);
    }

    private SelfUpdateTool NewTool(CountingHandler handler, LastUpdateStore marker, UpdateSnoozeStore? snooze)
    {
        var client = new GitHubReleaseClient(new HttpClient(handler), NullLogger<GitHubReleaseClient>.Instance);
        var engine = new SelfUpdateEngine(client, marker, NullLogger<SelfUpdateEngine>.Instance);
        var coordinator = new SelfUpdateCoordinator(engine, NullLogger<SelfUpdateCoordinator>.Instance);
        return new SelfUpdateTool(coordinator, updateSnooze: snooze);
    }

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }
    }
}
