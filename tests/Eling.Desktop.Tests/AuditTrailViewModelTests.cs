using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Audit Trail page: the two-trail merge, filters carried into the request,
/// per-trail cursor paging with de-duplication, and the error paths. The window
/// is always set explicitly, so the tests never depend on the clock.
/// </summary>
public class AuditTrailViewModelTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

        /// <summary>One queue per trail; each request dequeues the next page.</summary>
        public Dictionary<string, Queue<AuditEventListDto>> Pages { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<Uri> Requests { get; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request.RequestUri!);
            }

            var trail = request.RequestUri!.AbsolutePath.EndsWith("/changes", StringComparison.OrdinalIgnoreCase)
                ? "changes"
                : "access";
            AuditEventListDto? page = null;
            lock (Pages)
            {
                if (Pages.TryGetValue(trail, out var queue) && queue.Count > 0)
                {
                    page = queue.Dequeue();
                }
            }

            page ??= new AuditEventListDto([], null, default, default, 50);
            var body = "{\"code\":\"ok\",\"message\":\"ok\",\"data\":"
                       + JsonSerializer.Serialize(page, JsonOptions)
                       + "}";
            return Task.FromResult(new HttpResponseMessage(Status)
            {
                Content = new StringContent(body)
            });
        }
    }

    private static AuditEventDto Entry(
        string timestamp,
        string trail,
        string action,
        string actor = "agent",
        string? target = null,
        string? path = null,
        string? scope = null) => new(
        DateTimeOffset.Parse(timestamp, CultureInfo.InvariantCulture),
        trail,
        "memory",
        action,
        actor,
        "mcp",
        "success",
        scope,
        null,
        target,
        null,
        null,
        null,
        null,
        null,
        path,
        null,
        null);

    private static AuditEventListDto Page(string? cursor, params AuditEventDto[] items) => new(
        items,
        cursor,
        DateTime.Parse("2026-12-01", CultureInfo.InvariantCulture),
        DateTime.Parse("2026-12-08", CultureInfo.InvariantCulture),
        50);

    private static void QueuePage(StubHandler handler, string trail, params AuditEventListDto[] pages)
    {
        handler.Pages[trail] = new Queue<AuditEventListDto>(pages);
    }

    private static string QueryValue(Uri uri, string key)
    {
        foreach (var part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq > 0 && part[..eq] == key)
            {
                return Uri.UnescapeDataString(part[(eq + 1)..]);
            }
        }

        return "";
    }

    private static (AuditTrailViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        var vm = new AuditTrailViewModel(api, NullLogger<AuditTrailViewModel>.Instance)
        {
            FromDate = DateTime.Parse("2026-12-01", CultureInfo.InvariantCulture),
            ToDate = DateTime.Parse("2026-12-07", CultureInfo.InvariantCulture),
            Actor = "",
            Action = ""
        };
        return (vm, handler);
    }

    [Fact]
    public async Task LoadAsync_MergesBothTrailsNewestFirst()
    {
        var (vm, handler) = Create();
        QueuePage(handler, "changes",
            Page("c1",
                Entry("2026-12-05T10:00:00Z", "change", "c1"),
                Entry("2026-12-05T08:00:00Z", "change", "c2")));
        QueuePage(handler, "access",
            Page("a1",
                Entry("2026-12-05T09:00:00Z", "access", "a1"),
                Entry("2026-12-05T07:00:00Z", "access", "a2")));

        await vm.LoadAsync();

        Assert.Equal(new[] { "c1", "a1", "c2", "a2" }, vm.Items.Select(row => row.Action));
        Assert.True(vm.HasMore);
        Assert.False(vm.StatusIsError);
    }

    [Fact]
    public async Task LoadAsync_WindowIsTheWholeSelectedLocalDaysSentInUtc()
    {
        var (vm, handler) = Create();

        await vm.LoadAsync();

        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, uri =>
        {
            Assert.Equal(Utc(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Local)), QueryValue(uri, "from"));
            Assert.Equal(Utc(new DateTime(2026, 12, 7, 23, 59, 59, 999, DateTimeKind.Local)), QueryValue(uri, "to"));
            Assert.Equal("50", QueryValue(uri, "limit"));
            Assert.Equal("", QueryValue(uri, "cursor"));
        });
    }

    private static string Utc(DateTime local) =>
        new DateTimeOffset(local).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    [Fact]
    public async Task LoadAsync_ActorAndActionAreTrimmedIntoTheQuery()
    {
        var (vm, handler) = Create();
        vm.Actor = " alice ";
        vm.Action = "memory_save";

        await vm.LoadAsync();

        Assert.All(handler.Requests, uri =>
        {
            Assert.Equal("alice", QueryValue(uri, "actor"));
            Assert.Equal("memory_save", QueryValue(uri, "action"));
        });
    }

    [Fact]
    public async Task SetTrail_Changes_ReadsOnlyTheChangesEndpoint()
    {
        var (vm, handler) = Create();

        await vm.SetTrailCommand.Execute("changes").FirstAsync().ToTask();

        Assert.All(handler.Requests, uri => Assert.EndsWith("/api/audit/changes", uri.AbsolutePath));
        Assert.True(vm.IsChangesTrail);
        Assert.False(vm.IsAllTrail);
    }

    [Fact]
    public async Task LoadMore_KeepsOneCursorPerTrail_AndAppends()
    {
        var (vm, handler) = Create();
        QueuePage(handler, "changes",
            Page("c1", Entry("2026-12-05T10:00:00Z", "change", "c1")),
            Page(null, Entry("2026-12-05T06:00:00Z", "change", "c2")));
        QueuePage(handler, "access",
            Page("a1", Entry("2026-12-05T09:00:00Z", "access", "a1")),
            Page(null, Entry("2026-12-05T05:00:00Z", "access", "a2")));
        await vm.LoadAsync();

        await vm.LoadMoreAsync();

        Assert.Equal(new[] { "c1", "a1", "c2", "a2" }, vm.Items.Select(row => row.Action));
        var changes = handler.Requests.Where(uri => uri.AbsolutePath.EndsWith("/changes")).ToList();
        var access = handler.Requests.Where(uri => uri.AbsolutePath.EndsWith("/access")).ToList();
        Assert.Equal(2, changes.Count);
        Assert.Equal(2, access.Count);
        Assert.Equal("c1", QueryValue(changes[1], "cursor"));
        Assert.Equal("a1", QueryValue(access[1], "cursor"));
        Assert.False(vm.HasMore);
    }

    [Fact]
    public async Task LoadMore_DropsAnEntryAlreadyShown()
    {
        var (vm, handler) = Create();
        var first = Entry("2026-12-05T10:00:00Z", "change", "c1");
        QueuePage(handler, "changes",
            Page("c1", first),
            Page(null, first, Entry("2026-12-05T06:00:00Z", "change", "c2")));
        await vm.LoadAsync();

        await vm.LoadMoreAsync();

        Assert.Equal(new[] { "c1", "c2" }, vm.Items.Select(row => row.Action));
    }

    [Fact]
    public async Task InvertedWindow_ShowsAnError_AndCallsNothing()
    {
        var (vm, handler) = Create();
        vm.FromDate = DateTime.Parse("2026-12-10", CultureInfo.InvariantCulture);
        vm.ToDate = DateTime.Parse("2026-12-01", CultureInfo.InvariantCulture);

        await vm.LoadAsync();

        Assert.Empty(handler.Requests);
        Assert.True(vm.StatusIsError);
        Assert.Contains("bounded window", vm.StatusMessage);
    }

    [Fact]
    public async Task FailedRequest_ShowsTheError()
    {
        var (vm, handler) = Create();
        handler.Status = HttpStatusCode.InternalServerError;

        await vm.LoadAsync();

        Assert.Empty(vm.Items);
        Assert.True(vm.StatusIsError);
        Assert.Contains("Failed to load the audit trail", vm.StatusMessage);
    }

    [Fact]
    public void Row_FallsBackFromTargetToPath_AndDashesEmptyScope()
    {
        var row = AuditRow.From(Entry("2026-12-05T10:00:00Z", "access", "codebase_search", path: "/w/file.cs"));

        Assert.Equal("/w/file.cs", row.TargetText);
        Assert.Equal("\u2014", row.ScopeText);
        Assert.Equal("#38bdf8", row.TrailBrush);
    }

    [Fact]
    public async Task Filters_SuggestNames_AndHalfTypedTextWaitsForCommit()
    {
        var backend = new PageTestBackend();
        backend.Answers["GET /api/audit/filters"] = """{"actors":["agent"],"actions":["memory_save"]}""";
        var page = new AuditTrailViewModel(backend.Api(), NullLogger<AuditTrailViewModel>.Instance);

        await page.LoadFiltersAsync();
        page.Actor = "ag";
        await page.RefreshLiveAsync();

        Assert.Equal(["agent"], page.ActorOptions);
        Assert.Equal(["memory_save"], page.ActionOptions);
        Assert.DoesNotContain(backend.Requests, request => request.Contains("actor=ag"));

        await page.CommitFiltersAsync();

        Assert.Contains(backend.Requests, request => request.Contains("actor=ag"));
    }

    [Fact]
    public void Details_ShowStateBeforeAndAfterAChange()
    {
        var entry = new AuditEventDto(
            DateTimeOffset.UnixEpoch, "change", "memory", "memory_save", "agent", "mcp", "success",
            null, null, "note", null,
            new AuditMetadataDto("new text", ["a"], null, null),
            new AuditMetadataDto("old text", null, null, null),
            null, null, null, null, null);
        var page = new AuditTrailViewModel(new PageTestBackend().Api(), NullLogger<AuditTrailViewModel>.Instance);

        page.Open(AuditRow.From(entry));

        Assert.True(page.IsOpen);
        var fields = page.OpenRow!.Fields.ToDictionary(field => field.Label, field => field.Value);
        Assert.Equal("note", fields["Target"]);
        Assert.Contains("old text", fields["Before"]);
        Assert.Contains("new text", fields["After"]);
        Assert.False(fields.ContainsKey("Scope"));
        page.Close();
        Assert.False(page.IsOpen);
    }

    [Fact]
    public async Task Dates_AreLocalDaysOfThePickersType()
    {
        Assert.Equal(typeof(DateTime?), typeof(AuditTrailViewModel).GetProperty(nameof(AuditTrailViewModel.FromDate))!.PropertyType);
        Assert.Equal(typeof(DateTime?), typeof(AuditTrailViewModel).GetProperty(nameof(AuditTrailViewModel.ToDate))!.PropertyType);
        var backend = new PageTestBackend();
        var page = new AuditTrailViewModel(backend.Api(), NullLogger<AuditTrailViewModel>.Instance)
        {
            FromDate = new DateTime(2026, 12, 1),
            ToDate = new DateTime(2026, 12, 7)
        };

        await page.LoadAsync();

        var query = Uri.UnescapeDataString(backend.Requests[0]);
        var from = new DateTimeOffset(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Local)).ToUniversalTime();
        var to = new DateTimeOffset(new DateTime(2026, 12, 7, 23, 59, 59, 999, DateTimeKind.Local)).ToUniversalTime();
        Assert.Contains($"from={from.ToString("O", CultureInfo.InvariantCulture)}", query);
        Assert.Contains($"to={to.ToString("O", CultureInfo.InvariantCulture)}", query);
    }
}
