using System.Net;
using System.Net.Http;
using System.Text;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Logs page: the file list, the filtered read it sends, the footer it
/// reports, and the live tail merged over the history. No window, no UI thread.
/// </summary>
public class LogsViewModelTests
{
    private const string FilesJson = """
        {"directory":"C:\\logs","count":2,"files":[
          {"name":"backend.log","sizeBytes":2048,"lastWriteTimeUtc":"2026-12-15T02:00:00Z"},
          {"name":"backend-2026-12-14.log","sizeBytes":40960,"lastWriteTimeUtc":"2026-12-14T23:00:00Z"}
        ]}
        """;

    private const string HistoryInfoLine = "2026-12-15 10:00:00.000 +07:00 [INF] hello";
    private const string HistoryErrorLine = "2026-12-15 10:00:01.000 +07:00 [ERR] boom";

    private static string ReadJson(string file = "backend.log") => $$"""
        {"file":"{{file}}","directory":"C:\\logs","totalLines":5,"filteredTotal":5,"returned":2,
         "lines":["{{HistoryInfoLine}}","{{HistoryErrorLine}}"]}
        """;

    private const string TailSse =
        "data: {\"line\":\"2026-12-15 10:00:02.000 +07:00 [INF] fresh\"}\n\n" +
        "data: {\"line\":\"2026-12-15 10:00:03.000 +07:00 [ERR] failure\"}\n\n" +
        // Already in the history window: must not be shown twice.
        "data: {\"line\":\"2026-12-15 10:00:00.000 +07:00 [INF] hello\"}\n\n";

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body)
    };

    private sealed class StubHandler(string tailBody) : HttpMessageHandler
    {
        private int _tailRequests;

        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            lock (Urls)
            {
                Urls.Add(uri.PathAndQuery);
            }

            if (uri.AbsolutePath.EndsWith("/api/logs/tail", StringComparison.Ordinal))
            {
                // The reconnect loop asks again after the body ends; only the
                // first connection carries lines so the test sees each once.
                var first = Interlocked.Increment(ref _tailRequests) == 1;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(first ? tailBody : "", Encoding.UTF8, "text/event-stream")
                });
            }

            if (uri.AbsolutePath.EndsWith("/api/logs", StringComparison.Ordinal))
            {
                return Task.FromResult(Json(Envelope(FilesJson)));
            }

            if (uri.AbsolutePath.EndsWith("/api/logs/read", StringComparison.Ordinal))
            {
                var file = uri.Query.Contains("date=", StringComparison.Ordinal) ? "backend-2026-12-14.log" : "backend.log";
                return Task.FromResult(Json(Envelope(ReadJson(file))));
            }

            return Task.FromResult(Json("{}"));
        }
    }

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct) =>
            Task.FromResult<string?>("http://127.0.0.1:4417");

        public Task<string> EnsureRunningAsync(CancellationToken ct) =>
            Task.FromResult("http://127.0.0.1:4417");
    }

    private static (LogsViewModel Vm, StubHandler Handler, List<string> TailPaths) Create(string tailBody = TailSse)
    {
        var handler = new StubHandler(tailBody);
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var instance = new ElingInstance("local", "This PC", null);
        var address = new InstanceAddress(new InstanceConnection(instance, new FakeLocalBackend()));
        var tailPaths = new List<string>();
        var vm = new LogsViewModel(
            api,
            address,
            NullLogger<LogsViewModel>.Instance,
            NullLoggerFactory.Instance,
            path =>
            {
                tailPaths.Add(path);
                return new LogTailStream(
                    "http://127.0.0.1:1",
                    path,
                    NullLogger<LogTailStream>.Instance,
                    () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") });
            },
            action =>
            {
                action();
                return true;
            });
        return (vm, handler, tailPaths);
    }

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition was not reached in time.");
            }

            await Task.Delay(25);
        }
    }

    [Fact]
    public async Task LoadAsync_ListsFiles_AndReadsTheActiveFile()
    {
        var (vm, handler, _) = Create();

        await vm.LoadAsync();

        Assert.Equal(2, vm.Files.Count);
        Assert.True(vm.SelectedFile!.IsActive);
        Assert.Equal(2, vm.LogLines.Count);
        Assert.Contains("Showing 2 of 5 lines · backend.log", vm.FooterText);
        Assert.Contains(handler.Urls, url => url.StartsWith("/api/logs/read?stream=backend", StringComparison.Ordinal));
        Assert.Contains(handler.Urls, url => url.Contains("tail=500", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.Urls, url => url.Contains("date=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SelectingAnArchiveFile_ReadsThatDate()
    {
        var (vm, handler, _) = Create();
        await vm.LoadAsync();

        vm.SelectedFile = vm.Files.First(file => !file.IsActive);
        await vm.ApplyFiltersAsync();

        var lastRead = handler.Urls.Last(url => url.StartsWith("/api/logs/read", StringComparison.Ordinal));
        Assert.Contains("date=2026-12-14", lastRead, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Filters_AreSent_AndAllLevelIsOmitted()
    {
        var (vm, handler, _) = Create();
        await vm.LoadAsync();

        vm.Level = "ERROR";
        vm.Contains = "boom";
        vm.TailCount = 1000;
        await vm.ApplyFiltersAsync();

        var read = handler.Urls.Last(url => url.StartsWith("/api/logs/read", StringComparison.Ordinal));
        Assert.Contains("level=ERROR", read, StringComparison.Ordinal);
        Assert.Contains("contains=boom", read, StringComparison.Ordinal);
        Assert.Contains("tail=1000", read, StringComparison.Ordinal);

        vm.Level = "all";
        await vm.ApplyFiltersAsync();
        read = handler.Urls.Last(url => url.StartsWith("/api/logs/read", StringComparison.Ordinal));
        Assert.DoesNotContain("level=", read, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ToggleLive_UsesTheExistingTailEndpoint_AndMergesWithoutDuplicates()
    {
        var (vm, _, tailPaths) = Create();
        await vm.LoadAsync();
        vm.AtBottom = false;

        vm.ToggleLive();

        await WaitUntil(() => vm.LogLines.Count == 4);
        Assert.True(vm.Live);
        Assert.Equal("api/logs/tail?tail=500", tailPaths[0]);
        Assert.Single(vm.LogLines, row => row.Text.Contains("hello", StringComparison.Ordinal));
        Assert.Equal(2, vm.NewLinesCount);

        vm.AtBottom = true;
        Assert.Equal(0, vm.NewLinesCount);
        Assert.Contains("Live · 4 lines", vm.FooterText);

        vm.StopLive();
        Assert.False(vm.Live);
        Assert.Equal("History", vm.LiveBadgeText);
    }

    [Fact]
    public async Task LiveTail_AppliesTheLevelAndContainsFilters()
    {
        var (vm, _, tailPaths) = Create();
        await vm.LoadAsync();
        vm.Level = "ERROR";
        vm.Contains = "fail";

        vm.ToggleLive();

        await WaitUntil(() => vm.LogLines.Count == 3);
        Assert.Equal("api/logs/tail?level=ERROR&contains=fail&tail=500", tailPaths[0]);
        Assert.Contains(vm.LogLines, row => row.Text.Contains("failure", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.LogLines, row => row.Text.Contains("fresh", StringComparison.Ordinal));

        vm.StopLive();
    }

    [Fact]
    public void Wrap_SwitchesTheTextWrapping()
    {
        var (vm, _, _) = Create();

        Assert.Equal(Avalonia.Media.TextWrapping.NoWrap, vm.LogTextWrapping);
        vm.Wrap = true;
        Assert.Equal(Avalonia.Media.TextWrapping.Wrap, vm.LogTextWrapping);
    }
}
