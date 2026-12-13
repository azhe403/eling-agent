using Eling.Backend.Apiker;
using Eling.Core.Apiker;
using Eling.Core.Scope;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerImportSchedulerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "eling-apikersched-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Stamp = DateTimeOffset.Parse("2026-12-01T00:00:00Z");

    [Fact]
    public async Task RefreshDue_BlockedHost_RecordsReasonAndSchedulesNextRun()
    {
        Directory.CreateDirectory(_root);
        var userScope = new UserScope(_root);
        var store = new JsonApikerStore(userScope, NullLogger<JsonApikerStore>.Instance);
        var configStore = new ApikerConfigStore(userScope, NullLogger<ApikerConfigStore>.Instance);
        configStore.Update(current => current with { RestrictToAllowedHosts = true, AllowedHosts = [] });
        store.Update(current => current with
        {
            Modules = [new ApikerModule("m1", "Scheduled", null, null, 0, Stamp, Stamp)],
            Requests = [new ApikerRequest("req-a", "m1", "ping", [], "openapi", "spec-a", "ping", Stamp, Stamp)],
            SpecSources =
            [
                new ApikerSpecSource("spec-a", "m1", "url", "https://specs.example.com/openapi.json", null, "payload",
                    null, null, 1, true, 90, Stamp, null, null, null, Stamp, Stamp),
            ],
        });
        var scheduler = new ApikerImportScheduler(store, configStore, NullLogger<ApikerImportScheduler>.Instance);
        var started = DateTimeOffset.UtcNow;

        await scheduler.RefreshDueAsync();

        var spec = Assert.Single(store.GetSnapshot().SpecSources);
        Assert.Equal("error", spec.LastStatus);
        Assert.Contains("host", spec.LastError);
        Assert.True(spec.NextRunAt >= started.AddMinutes(89));
        Assert.Equal("req-a", Assert.Single(store.GetSnapshot().Requests).Id);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(1, 120)]
    [InlineData(2, 240)]
    [InlineData(3, 360)]
    [InlineData(4, 360)]
    [InlineData(10, 360)]
    public void NextRun_DoublesPerConsecutiveFailure_UpToTheCap(int failures, int expectedMinutes)
    {
        var next = ApikerImportScheduler.ComputeNextRunAt(Source(intervalMinutes: null, failures), Stamp);

        Assert.Equal(Stamp.AddMinutes(expectedMinutes), next);
    }

    [Fact]
    public void NextRun_KeepsTheConfiguredInterval_WhenHealthy()
    {
        var next = ApikerImportScheduler.ComputeNextRunAt(Source(intervalMinutes: 90, failures: 0), Stamp);

        Assert.Equal(Stamp.AddMinutes(90), next);
    }

    [Theory]
    [InlineData(0, 1440)]
    [InlineData(1, 1440)]
    [InlineData(4, 1440)]
    public void NextRun_NeverShortensAnIntervalLongerThanTheBackoffCap(int failures, int expectedMinutes)
    {
        // A daily source is not pulled in to the 6h backoff cap - neither while
        // healthy nor while failing (the cap is a ceiling, not a cadence).
        var next = ApikerImportScheduler.ComputeNextRunAt(Source(intervalMinutes: 1440, failures), Stamp);

        Assert.Equal(Stamp.AddMinutes(expectedMinutes), next);
    }

    private static ApikerSpecSource Source(int? intervalMinutes, int failures) => new(
        "spec-a", "m1", "url", "https://specs.example.com/openapi.json", null, "payload",
        null, null, 0, true, intervalMinutes, Stamp, null, null, null, Stamp, Stamp, failures);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
