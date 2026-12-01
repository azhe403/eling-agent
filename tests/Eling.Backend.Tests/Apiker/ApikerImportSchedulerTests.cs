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

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
