using System.Net;
using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Text.Json;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The Shell Jobs page: the registry list, the restart-policy dropdown (the
/// parity feature), the action routes and the log tail, all against the same
/// REST shape the dashboard card uses.
/// </summary>
public class ShellJobsViewModelTests
{
    private sealed record JobState(
        string Id,
        string Command,
        string Status,
        string RestartPolicy,
        string? Tag = null,
        int Pid = 1234);

    private static string Envelope(string data) => "{\"code\":\"ok\",\"message\":\"ok\",\"data\":" + data + "}";

    private static string JobJson(JobState job) => JsonSerializer.Serialize(new
    {
        id = job.Id,
        command = job.Command,
        workingDirectory = "/workspace/demo",
        pid = job.Pid,
        status = job.Status,
        startedAt = "2026-12-16T05:00:00Z",
        finishedAt = (string?)null,
        exitCode = (int?)null,
        stopReason = (string?)null,
        tag = job.Tag,
        restartPolicy = job.RestartPolicy
    });

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly List<JobState> _jobs =
        [
            new("j1", "dotnet watch --project src/desktop", "Running", "Always", "desktop-dev"),
            new("j2", "pnpm dev:frontend", "Exited", "Off")
        ];

        public List<string> Requests { get; } = [];
        public List<string> Bodies { get; } = [];

        /// <summary>Makes the list read fail, as a dead backend would.</summary>
        public bool FailList { get; set; }

        /// <summary>The log tail the log route answers with.</summary>
        public string[] LogLines { get; set; } = ["first line", "second line"];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests)
            {
                Requests.Add($"{request.Method} {path}");
            }

            if (request.Content is not null)
            {
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                lock (Bodies)
                {
                    Bodies.Add(body);
                }

                if (request.Method == HttpMethod.Put && path.EndsWith("/policy", StringComparison.Ordinal))
                {
                    var id = path.Split('/')[^2];
                    using var document = JsonDocument.Parse(body);
                    var policy = document.RootElement.GetProperty("policy").GetString()!;
                    var index = _jobs.FindIndex(job => job.Id == id);
                    _jobs[index] = _jobs[index] with { RestartPolicy = policy };
                    return Json(Envelope(JobJson(_jobs[index])));
                }
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/log", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                return Json(Envelope(JsonSerializer.Serialize(new
                {
                    jobId = id,
                    status = "Running",
                    lines = LogLines,
                    truncated = false,
                    nextOffset = 21
                })));
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/api/shell/jobs", StringComparison.Ordinal))
            {
                if (FailList)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                }

                return Json(Envelope("[" + string.Join(",", _jobs.Select(JobJson)) + "]"));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/stop", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                var index = _jobs.FindIndex(job => job.Id == id);
                _jobs[index] = _jobs[index] with { Status = "Stopped" };
                return Json(Envelope(JobJson(_jobs[index])));
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/restart", StringComparison.Ordinal))
            {
                var id = path.Split('/')[^2];
                var index = _jobs.FindIndex(job => job.Id == id);
                _jobs[index] = _jobs[index] with { Status = "Stopped" };
                // The backend creates a new record that inherits the old settings.
                var rerun = new JobState("j3", _jobs[index].Command, "Running", _jobs[index].RestartPolicy, _jobs[index].Tag, 4321);
                _jobs.Add(rerun);
                return Json(Envelope(JobJson(rerun)));
            }

            if (request.Method == HttpMethod.Delete)
            {
                var id = path.Split('/')[^1];
                _jobs.RemoveAll(job => job.Id == id);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return Json(Envelope("{}"));
        }

        private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body)
        };
    }

    private static (ShellJobsViewModel Vm, StubHandler Handler) Create()
    {
        var handler = new StubHandler();
        var api = new ElingApiClient(() => "http://127.0.0.1:1", NullLogger<ElingApiClient>.Instance)
        {
            HttpClientFactory = () => new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1/") }
        };
        return (new ShellJobsViewModel(api, NullLogger<ShellJobsViewModel>.Instance), handler);
    }

    [Fact]
    public async Task LoadAsync_ListsJobs_WithTheAutoStartBadgeOnlyForASetPolicy()
    {
        var (vm, _) = Create();

        await vm.LoadAsync();

        Assert.Equal(["j1", "j2"], vm.Jobs.Select(job => job.Id));
        var always = vm.Jobs[0];
        Assert.True(always.HasPolicyBadge);
        Assert.Equal("Always", always.PolicyBadge);
        var off = vm.Jobs[1];
        Assert.False(off.HasPolicyBadge);
        Assert.Contains("1 running", vm.Summary);
    }

    [Fact]
    public async Task Query_FiltersByCommandStatusOrTag()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();

        vm.Query = "frontend";

        var row = Assert.Single(vm.Jobs);
        Assert.Equal("j2", row.Id);
    }

    [Fact]
    public async Task SelectingPolicy_SavesOnlyThatPolicy_ForTheSelectedJob()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];

        vm.SelectedPolicy = vm.Policies.Single(option => option.Value == "OnFailure");
        await vm.PendingPolicySave!;

        Assert.Contains("PUT /api/shell/jobs/j1/policy", handler.Requests);
        Assert.Contains("\"policy\":\"OnFailure\"", Assert.Single(handler.Bodies));
        Assert.Equal("OnFailure", vm.SelectedJob!.RestartPolicy);
        Assert.Equal("On failure", vm.SelectedJob!.PolicyBadge);
    }

    [Fact]
    public async Task SelectingAnotherJob_DoesNotSaveItsStoredPolicy()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];

        vm.SelectedJob = vm.Jobs[1];

        Assert.Empty(handler.Bodies);
        Assert.Equal("Off", vm.SelectedPolicy!.Value);
    }

    [Fact]
    public async Task LogFrames_ReplaceThenAppend_AndSelectionStartsFollowing()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        vm.IsFollowing = false;
        vm.SelectedJob = vm.Jobs[0];
        await vm.PendingLogLoad!;
        Assert.True(vm.IsFollowing);
        var id = vm.Jobs[0].Id;

        vm.OnLogFrame(id, """{"reset":true,"lines":["a"],"status":"Running"}""");
        vm.OnLogFrame(id, """{"reset":false,"lines":["\u001b[32mb\u001b[0m"],"status":"Running"}""");
        vm.OnLogFrame(id, """{"status":"Exited"}""");
        vm.OnLogFrame("another", """{"reset":true,"lines":["x"],"status":"Running"}""");

        Assert.Equal($"a{Environment.NewLine}b", vm.LogText);
    }

    [Fact]
    public async Task LogSearch_Pause_Wrap_AndStart()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        Assert.Null(vm.SelectedPolicy);
        vm.SelectedJob = vm.Jobs[0];
        await vm.PendingLogLoad!;

        vm.LogQuery = "SECOND";
        Assert.DoesNotContain("first line", vm.LogText);
        Assert.Contains("second line", vm.LogText);
        Assert.StartsWith("1 of", vm.LogMatchText);

        vm.TogglePause();
        vm.ToggleWrap();
        Assert.True(vm.IsPaused);
        Assert.False(vm.IsWrapped);
        Assert.Equal(!vm.Jobs[0].IsRunning, vm.CanStart);
    }

    [Fact]
    public async Task Sort_AsksTheBackendInTheChosenOrder()
    {
        var backend = new PageTestBackend();
        backend.Answers["GET /api/shell/jobs"] = "[]";
        var vm = new ShellJobsViewModel(backend.Api(), NullLogger<ShellJobsViewModel>.Instance);

        vm.Sort.Choices[3].Choose();
        vm.Sort.Reverse();
        await vm.LoadAsync();

        Assert.Contains("GET /api/shell/jobs?sort=started&order=desc", backend.Requests);
        Assert.StartsWith("No jobs yet", vm.EmptyText);
    }

    [Fact]
    public async Task SelectingAJob_LoadsItsLogTail()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();

        vm.SelectedJob = vm.Jobs[0];
        await vm.PendingLogLoad!;

        Assert.Contains("first line", vm.LogText);
        Assert.Contains("second line", vm.LogText);
    }

    [Fact]
    public async Task Polling_KeepsTheSelectedRow()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];
        var selected = vm.SelectedJob;

        await vm.LoadAsync();

        Assert.Same(selected, vm.SelectedJob);
    }

    [Fact]
    public async Task Stop_PostsAndRefreshesTheRow()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];

        await vm.StopCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("POST /api/shell/jobs/j1/stop", handler.Requests);
        Assert.Equal("Stopped", vm.SelectedJob!.Status);
        Assert.False(vm.CanStop);
    }

    [Fact]
    public async Task Restart_PostsAndReportsTheRerun()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];

        await vm.RestartCommand.Execute().FirstAsync().ToTask();
        // The toolbar now asks first; confirming does the rerun.
        Assert.True(vm.HasPendingRestart);
        await vm.ConfirmRestartAsync();

        Assert.Contains("POST /api/shell/jobs/j1/restart", handler.Requests);
        Assert.Contains("j3", vm.StatusMessage);
    }

    [Fact]
    public async Task Forget_DeletesAndClearsTheSelection()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[1];

        await vm.ForgetCommand.Execute().FirstAsync().ToTask();

        Assert.Contains("DELETE /api/shell/jobs/j2", handler.Requests);
        Assert.Null(vm.SelectedJob);
        Assert.DoesNotContain(vm.Jobs, job => job.Id == "j2");
    }

    [Fact]
    public async Task RefreshTick_BacksOffWhileFailing_ThenClearsTheBannerOnSuccess()
    {
        var (vm, handler) = Create();
        handler.FailList = true;

        await vm.RefreshTickAsync();
        Assert.True(vm.StatusIsError);
        var message = vm.StatusMessage;
        Assert.Equal(TimeSpan.FromSeconds(2), vm.RefreshInterval);

        await vm.RefreshTickAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), vm.RefreshInterval);
        // The banner keeps the first message instead of flickering per retry.
        Assert.Equal(message, vm.StatusMessage);

        await vm.RefreshTickAsync();
        Assert.Equal(TimeSpan.FromSeconds(10), vm.RefreshInterval);
        await vm.RefreshTickAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), vm.RefreshInterval);
        await vm.RefreshTickAsync();
        Assert.Equal(TimeSpan.FromSeconds(30), vm.RefreshInterval);

        handler.FailList = false;
        await vm.RefreshTickAsync();
        Assert.False(vm.StatusIsError);
        Assert.False(vm.HasStatus);
        Assert.Equal(TimeSpan.FromSeconds(2), vm.RefreshInterval);
        Assert.NotEmpty(vm.Jobs);
    }

    [Fact]
    public async Task Restart_FollowsTheRerun_SoThePolicyShowsTheInheritedValue()
    {
        var (vm, _) = Create();
        await vm.LoadAsync();
        vm.SelectedJob = vm.Jobs[0];

        await vm.RestartRowAsync(vm.Jobs[0]);

        Assert.Equal("j3", vm.SelectedJob?.Id);
        Assert.Equal("Always", vm.SelectedPolicy?.Value);
    }

    [Fact]
    public async Task RestartAsksFirst_AndDontAskAgainSkipsTheQuestionNextTime()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var row = vm.Jobs[0];

        await vm.RequestRestart(row);
        Assert.True(vm.HasPendingRestart);
        Assert.DoesNotContain("POST /api/shell/jobs/j1/restart", handler.Requests);

        vm.DontAskAgain = true;
        await vm.ConfirmRestartAsync();

        Assert.False(vm.HasPendingRestart);
        Assert.False(vm.AskBeforeRestart);
        Assert.Contains("POST /api/shell/jobs/j1/restart", handler.Requests);

        // With the question off, the next restart runs straight away.
        await vm.RequestRestart(vm.Jobs[0]);
        Assert.False(vm.HasPendingRestart);
    }

    [Fact]
    public void CancelAndToggle_KeepTheRestartPreferenceUnderControl()
    {
        var (vm, handler) = Create();

        vm.RequestRestart(new ShellJobRow(new ShellJobRecordDto { Id = "j9", Status = "Stopped" }));
        Assert.True(vm.HasPendingRestart);
        vm.CancelRestart();
        Assert.False(vm.HasPendingRestart);
        Assert.Empty(handler.Requests);

        Assert.True(vm.AskBeforeRestart);
        vm.ToggleAskBeforeRestart();
        Assert.False(vm.AskBeforeRestart);
        vm.ToggleAskBeforeRestart();
        Assert.True(vm.AskBeforeRestart);
    }

    [Fact]
    public async Task RowActions_WorkOnTheirRow_WithoutSelectingIt()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();
        var running = vm.Jobs[0];

        await vm.StopRowAsync(running);

        Assert.Contains("POST /api/shell/jobs/j1/stop", handler.Requests);
        // The action did not open the job in the detail panel.
        Assert.Null(vm.SelectedJob);
    }

    [Fact]
    public async Task RowRestartAndForget_UseTheRowRoutes_AndForgetSkipsARunningJob()
    {
        var (vm, handler) = Create();
        await vm.LoadAsync();

        // Forgetting a running job is refused before any request.
        var running = vm.Jobs.First(job => job.Id == "j1");
        await vm.ForgetRowAsync(running);
        Assert.DoesNotContain("DELETE /api/shell/jobs/j1", handler.Requests);

        await vm.RestartRowAsync(running);
        Assert.Contains("POST /api/shell/jobs/j1/restart", handler.Requests);

        var finished = vm.Jobs.First(job => job.Id == "j2");
        await vm.ForgetRowAsync(finished);
        Assert.Contains("DELETE /api/shell/jobs/j2", handler.Requests);
    }

    [Fact]
    public void ParseTargetReadsThePortFromTheCommand()
    {
        Assert.Equal("http://127.0.0.1:4427", JobHealthProbe.ParseTarget("next dev -p 4427"));
        Assert.Equal("http://127.0.0.1:14031", JobHealthProbe.ParseTarget("dotnet run --urls http://*:14031"));
        Assert.Null(JobHealthProbe.ParseTarget("dotnet watch --non-interactive"));
    }

    [Fact]
    public void LogFallbackFlagsABuildError_AndClearsWhenTheLogRecovers()
    {
        Assert.Null(JobHealthProbe.FromLog("GET / 200 in 3ms"));
        var failed = JobHealthProbe.FromLog("error CS0246: missing type");
        Assert.NotNull(failed);
        Assert.Contains("build error", failed!.Label);
        Assert.Null(JobHealthProbe.FromLog("error CS0246: missing type" + Environment.NewLine + "Build succeeded."));
    }

    [Fact]
    public async Task ProbeUsesTheFirstStandardPathThatAnswers()
    {
        var probe = new JobHealthProbe(() => new HttpClient(new PathHandler()));

        var health = await probe.ProbeAsync("http://127.0.0.1:1");

        Assert.Equal("ok", health.Kind);
        Assert.Contains("/health", health.Label);
    }

    [Fact]
    public async Task SelectingAJobWithAFailingLogShowsTheHealthBadge()
    {
        var (vm, handler) = Create();
        handler.LogLines = ["error CS0246: missing type"];
        await vm.LoadAsync();

        vm.SelectedJob = vm.Jobs[0];
        await vm.PendingLogLoad!;

        Assert.True(vm.HasHealthBadge);
        Assert.Contains("build error", vm.HealthLabel);
        Assert.Equal("#ef4444", vm.HealthForeground);
    }

    private sealed class PathHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            return Task.FromResult(path == "/health"
                ? new HttpResponseMessage(HttpStatusCode.OK)
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
