using Eling.Backend.Apiker;

namespace Eling.Backend.Tests.Apiker;

public sealed class ApikerApprovalTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "eling-apiker-approvals-" + Guid.NewGuid().ToString("N")[..8]);

    private ApikerApprovalStore Store() => new(_directory);

    private ApikerApprovalGate Gate(ApikerApprovalStore store, int waitMs = 3000) =>
        new(store, ApikerAutoAllowStore.For(_directory), TimeSpan.FromMilliseconds(waitMs), TimeSpan.FromMilliseconds(20));

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    [Theory]
    [InlineData("GET", false)]
    [InlineData("get", false)]
    [InlineData("HEAD", false)]
    [InlineData("OPTIONS", false)]
    [InlineData("POST", true)]
    [InlineData("put", true)]
    [InlineData("PATCH", true)]
    [InlineData("DELETE", true)]
    [InlineData("PURGE", true)]
    public void NeedsApproval_OnlyTheReadMethodsPass(string method, bool expected)
    {
        Assert.Equal(expected, ApikerApprovalGate.NeedsApproval(method));
    }

    [Fact]
    public async Task Request_WithoutReason_IsRefusedAndNothingIsQueued()
    {
        var store = Store();

        var outcome = await Gate(store).RequestAsync("mod-1", "DELETE", "http://x/a", null, "DELETE /a", "  ", CancellationToken.None);

        Assert.False(outcome.Approved);
        Assert.Equal("approval_required", outcome.Code);
        Assert.Empty(store.Pending());
    }

    [Fact]
    public async Task Request_WaitsForApproval_ThenIsAllowedOnce()
    {
        var store = Store();
        var waiting = Gate(store).RequestAsync("mod-1", "POST", "http://x/a", "{\"a\":1}", "POST /a", "create it", CancellationToken.None);

        var pending = await WaitForPending(store);
        Assert.Equal("POST", pending.Method);
        Assert.Equal("create it", pending.Reason);
        Assert.Equal("{\"a\":1}", pending.Body);
        Assert.True(store.Decide(pending.Id, approve: true));

        var outcome = await waiting;
        Assert.True(outcome.Approved);
        Assert.Equal(ApikerApprovalStatus.Executing, store.Find(pending.Id)!.Status);
        Assert.Empty(store.Pending());
    }

    [Fact]
    public async Task Request_Denied_IsRefusedWithItsCode()
    {
        var store = Store();
        var waiting = Gate(store).RequestAsync("mod-1", "DELETE", "http://x/a", null, "DELETE /a", "clean up", CancellationToken.None);

        store.Decide((await WaitForPending(store)).Id, approve: false);

        var outcome = await waiting;
        Assert.False(outcome.Approved);
        Assert.Equal("denied", outcome.Code);
    }

    [Fact]
    public async Task Request_NobodyAnswers_ExpiresAndCanNoLongerBeApproved()
    {
        var store = Store();

        var outcome = await Gate(store, waitMs: 150).RequestAsync("mod-1", "PUT", "http://x/a", null, "PUT /a", "update", CancellationToken.None);

        Assert.False(outcome.Approved);
        Assert.Equal("approval_timeout", outcome.Code);
        var expired = store.Find(Assert.Single(store.All()).Id)!;
        Assert.Equal(ApikerApprovalStatus.Expired, expired.Status);
        Assert.False(store.Decide(expired.Id, approve: true));
    }

    [Fact]
    public async Task Request_Cancelled_ExpiresTheEntry()
    {
        var store = Store();
        using var cts = new CancellationTokenSource();
        var waiting = Gate(store).RequestAsync("mod-1", "POST", "http://x/a", null, "POST /a", "why", cts.Token);
        var pending = await WaitForPending(store);

        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(ApikerApprovalStatus.Expired, store.Find(pending.Id)!.Status);
    }

    [Fact]
    public void Decide_OnAnEntryNobodyIsWaitingFor_IsRefused()
    {
        var store = Store();
        var stale = store.Create("mod-1", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow.AddMinutes(-5));

        Assert.False(store.Decide(stale.Id, approve: true));
        Assert.Equal(ApikerApprovalStatus.Expired, store.Find(stale.Id)!.Status);
    }

    [Fact]
    public void Decide_TwiceOrUnknown_IsRefused()
    {
        var store = Store();
        var request = store.Create("mod-1", "POST", "http://x/a", null, "POST /a", "why", DateTimeOffset.UtcNow);

        Assert.True(store.Decide(request.Id, approve: true));
        Assert.False(store.Decide(request.Id, approve: false));
        Assert.False(store.Decide("missing", approve: true));
    }

    [Fact]
    public void Store_KeepsALongBodyShortAndWritesIndentedJson()
    {
        var store = Store();
        store.Create("mod-1", "POST", "http://x/a", new string('x', 5000), "POST /a", "why", DateTimeOffset.UtcNow);

        Assert.True(Assert.Single(store.All()).Body!.Length < 2200);
        Assert.Contains('\n', File.ReadAllText(Path.Combine(_directory, "approvals.json")));
    }

    [Fact]
    public void AutoAllow_GrantIsActiveUntilItEndsOrIsRevoked()
    {
        var allow = ApikerAutoAllowStore.For(_directory);

        Assert.False(allow.IsActive("mod-1", "POST"));
        var until = allow.Grant("mod-1", "POST", TimeSpan.FromMinutes(5));

        Assert.True(allow.IsActive("mod-1", "POST"));
        Assert.False(allow.IsActive("mod-1", "DELETE"));
        Assert.False(allow.IsActive("mod-1", "PUT"));
        Assert.False(allow.IsActive("mod-2", "POST"));
        Assert.Equal("mod-1", Assert.Single(allow.Active()).ModuleId);
        Assert.True(until > DateTimeOffset.UtcNow);

        allow.Revoke("mod-1");
        Assert.False(allow.IsActive("mod-1", "POST"));
        Assert.Empty(allow.Active());
    }

    [Fact]
    public void AutoAllow_EachMethodHasItsOwnWindow()
    {
        var allow = ApikerAutoAllowStore.For(_directory);

        allow.Grant("mod-1", "POST", TimeSpan.FromMinutes(5));
        allow.Grant("mod-1", "DELETE", TimeSpan.FromMinutes(5));

        Assert.Equal(2, allow.Active().Count);
        allow.Revoke("mod-1", "POST");
        Assert.False(allow.IsActive("mod-1", "POST"));
        Assert.True(allow.IsActive("mod-1", "DELETE"));
    }

    [Fact]
    public void AutoAllow_LegacyEntryWithoutMethodKeepsItsOldReach()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "auto-allow.json"),
            $$"""[{ "moduleId": "mod-1", "expiresAt": "{{DateTimeOffset.UtcNow.AddHours(1):O}}" }]""");
        var allow = ApikerAutoAllowStore.For(_directory);

        Assert.True(allow.IsActive("mod-1", "POST"));
        Assert.False(allow.IsActive("mod-1", "DELETE"));
    }

    [Fact]
    public void AutoAllow_AnEndedWindowIsGone()
    {
        var allow = ApikerAutoAllowStore.For(_directory);
        allow.Grant("mod-1", "POST", TimeSpan.FromMilliseconds(30));

        Thread.Sleep(80);

        Assert.False(allow.IsActive("mod-1", "POST"));
        Assert.Empty(allow.Active());
    }

    [Fact]
    public async Task Request_InsideAnAutoAllowWindow_PassesWithoutQueueOrReason()
    {
        var store = Store();
        ApikerAutoAllowStore.For(_directory).Grant("mod-1", "POST", TimeSpan.FromMinutes(5));

        var outcome = await Gate(store).RequestAsync("mod-1", "POST", "http://x/a", null, "POST /a", null, CancellationToken.None);

        Assert.True(outcome.Approved);
        Assert.Empty(store.All());
    }

    [Fact]
    public async Task Request_PostWindowDoesNotAllowADelete()
    {
        var store = Store();
        ApikerAutoAllowStore.For(_directory).Grant("mod-1", "POST", TimeSpan.FromMinutes(5));

        var outcome = await Gate(store, waitMs: 100).RequestAsync("mod-1", "DELETE", "http://x/a", null, "DELETE /a", "clean up", CancellationToken.None);

        Assert.False(outcome.Approved);
        Assert.Equal("approval_timeout", outcome.Code);
        Assert.Single(store.All());
    }

    [Fact]
    public async Task Request_DeleteWindowAllowsOnlyDelete()
    {
        var store = Store();
        ApikerAutoAllowStore.For(_directory).Grant("mod-1", "DELETE", TimeSpan.FromMinutes(5));

        var deleted = await Gate(store).RequestAsync("mod-1", "DELETE", "http://x/a", null, "DELETE /a", null, CancellationToken.None);
        var posted = await Gate(store, waitMs: 100).RequestAsync("mod-1", "POST", "http://x/a", null, "POST /a", "why", CancellationToken.None);

        Assert.True(deleted.Approved);
        Assert.Equal("approval_timeout", posted.Code);
    }

    [Fact]
    public async Task Request_AnotherModulesWindowDoesNotApply()
    {
        var store = Store();
        ApikerAutoAllowStore.For(_directory).Grant("mod-2", "PUT", TimeSpan.FromMinutes(5));

        var outcome = await Gate(store, waitMs: 100).RequestAsync("mod-1", "PUT", "http://x/a", null, "PUT /a", "why", CancellationToken.None);

        Assert.Equal("approval_timeout", outcome.Code);
    }

    private static async Task<ApikerApproval> WaitForPending(ApikerApprovalStore store)
    {
        for (var i = 0; i < 200; i++)
        {
            var pending = store.Pending();
            if (pending.Count > 0) return pending[0];
            await Task.Delay(10);
        }
        throw new TimeoutException("no pending approval appeared");
    }
}
