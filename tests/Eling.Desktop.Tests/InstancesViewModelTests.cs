using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>
/// The instance catalog: validation, persistence, the active row, and the
/// health refresh that drives each row's status dot.
/// </summary>
[Collection(UserScopeCollection.Name)]
public sealed class InstancesViewModelTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"instances-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly DesktopSettingsStore _settings = new(NullLogger<DesktopSettingsStore>.Instance);

    public InstancesViewModelTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public string? ProbeResult = "http://127.0.0.1:4417";

        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct) => Task.FromResult(ProbeResult);

        public Task<string> EnsureRunningAsync(CancellationToken ct)
            => Task.FromResult(ProbeResult ?? "http://127.0.0.1:4417");
    }

    private InstancesViewModel CreateViewModel(
        HttpMessageHandler? handler = null,
        FakeLocalBackend? localBackend = null,
        Func<Action, bool>? uiDispatcher = null)
    {
        handler ??= new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        return new InstancesViewModel(
            _settings,
            localBackend ?? new FakeLocalBackend(),
            NullLogger<InstancesViewModel>.Instance,
            () => new HttpClient(handler, disposeHandler: false),
            uiDispatcher ?? (action =>
            {
                action();
                return true;
            }));
    }

    [Fact]
    public void AddInstance_Persists_AndAppears()
    {
        using var vm = CreateViewModel();
        var initialActive = vm.ActiveRow;
        Assert.NotNull(initialActive);
        Assert.True(initialActive.IsActive);
        Assert.Equal("This PC", initialActive.AddressDisplay);

        var error = vm.AddInstance("  Rumah  ", "192.168.1.10:4417");

        Assert.Null(error);
        var row = Assert.Single(vm.Items, r => r.Model.Name == "Rumah");
        Assert.Equal("http://192.168.1.10:4417", row.Model.Url);
        Assert.Equal("http://192.168.1.10:4417", row.AddressDisplay);
        Assert.False(row.IsActive);

        // Adding never activates: the local row stays active.
        Assert.Same(initialActive, vm.ActiveRow);
        Assert.Equal(initialActive.Model.Id, _settings.GetActiveInstanceId());

        var stored = _settings.GetInstances();
        Assert.Contains(stored, i => i.Name == "Rumah" && i.Url == "http://192.168.1.10:4417");
    }

    [Fact]
    public void AddInstance_Rejects_DuplicateName_DuplicateUrl_InvalidUrl()
    {
        using var vm = CreateViewModel();
        Assert.Null(vm.AddInstance("Rumah", "http://192.168.1.10:4417"));

        var duplicateName = vm.AddInstance("rumah", "192.168.1.11:4417");
        Assert.NotNull(duplicateName);
        Assert.Contains("name", duplicateName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(duplicateName, vm.AddError);

        var duplicateLocalName = vm.AddInstance("this pc", "192.168.1.12:4417");
        Assert.NotNull(duplicateLocalName);

        var duplicateUrl = vm.AddInstance("Kantor", "192.168.1.10:4417");
        Assert.NotNull(duplicateUrl);
        Assert.Contains("address", duplicateUrl, StringComparison.OrdinalIgnoreCase);

        var invalidUrl = vm.AddInstance("Kantor", "not a url");
        Assert.NotNull(invalidUrl);

        var missingAddress = vm.AddInstance("Kantor", "   ");
        Assert.NotNull(missingAddress);

        var missingName = vm.AddInstance("   ", "192.168.1.13:4417");
        Assert.NotNull(missingName);

        var longName = vm.AddInstance(new string('a', 65), "192.168.1.13:4417");
        Assert.NotNull(longName);

        // Nothing above was accepted; a name exactly 64 long is.
        Assert.Null(vm.AddInstance(new string('a', 64), "192.168.1.13:4417"));
        Assert.Equal(3, vm.Items.Count);
        Assert.Equal(3, _settings.GetInstances().Count);
    }

    [Fact]
    public void LocalRow_CannotBeRemoved()
    {
        using var vm = CreateViewModel();
        var local = Assert.Single(vm.Items, r => r.Model.IsLocal);

        var error = vm.RemoveInstance(local);

        Assert.Equal("This PC cannot be removed.", error);
        Assert.Contains(local, vm.Items);
        Assert.Single(_settings.GetInstances());
    }

    [Fact]
    public void RemoveActive_ActivatesFirstRemaining()
    {
        using var vm = CreateViewModel();
        Assert.Null(vm.AddInstance("Rumah", "http://192.168.1.10:4417"));
        var remote = Assert.Single(vm.Items, r => r.Model.Name == "Rumah");
        vm.Activate(remote);
        Assert.True(remote.IsActive);

        var error = vm.RemoveInstance(remote);

        Assert.Null(error);
        Assert.DoesNotContain(remote, vm.Items);
        var active = vm.ActiveRow;
        Assert.NotNull(active);
        Assert.True(active.Model.IsLocal);
        Assert.True(active.IsActive);
        Assert.Equal(active.Model.Id, _settings.GetActiveInstanceId());
    }

    [Fact]
    public void Remove_RaisesInstanceRemoved_ForTheRemovedEntry()
    {
        using var vm = CreateViewModel();
        Assert.Null(vm.AddInstance("Rumah", "http://192.168.1.10:4417"));
        var remote = Assert.Single(vm.Items, r => r.Model.Name == "Rumah");
        var removed = new List<ElingInstance>();
        vm.InstanceRemoved += instance => removed.Add(instance);

        vm.RemoveInstance(remote);

        Assert.Same(remote.Model, Assert.Single(removed));
    }

    [Fact]
    public void Activate_RaisesActiveChanged_AndPersists()
    {
        using var vm = CreateViewModel();
        Assert.Null(vm.AddInstance("Rumah", "http://192.168.1.10:4417"));
        var remote = Assert.Single(vm.Items, r => r.Model.Name == "Rumah");
        var raised = new List<InstanceRowViewModel>();
        vm.ActiveChanged += row => raised.Add(row);

        vm.Activate(remote);

        Assert.Same(remote, Assert.Single(raised));
        Assert.True(remote.IsActive);
        Assert.Same(remote, vm.ActiveRow);
        Assert.Equal(remote.Model.Id, _settings.GetActiveInstanceId());

        // Activating the already active row changes nothing.
        vm.Activate(remote);
        Assert.Single(raised);
    }

    [Fact]
    public async Task RefreshStatuses_MapsOnlineAndOffline()
    {
        var handler = new StubHandler(request => request.RequestUri!.Port == 5001
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var vm = CreateViewModel(handler);
        Assert.Null(vm.AddInstance("Online", "http://127.0.0.1:5001"));
        Assert.Null(vm.AddInstance("Offline", "http://127.0.0.1:5002"));
        var online = Assert.Single(vm.Items, r => r.Model.Name == "Online");
        var offline = Assert.Single(vm.Items, r => r.Model.Name == "Offline");
        Assert.Equal(InstanceStatus.Unknown, online.Status);
        Assert.Equal("#6b7280", online.StatusColor);

        await vm.RefreshStatusesAsync();

        var local = Assert.Single(vm.Items, r => r.Model.IsLocal);
        Assert.Equal(InstanceStatus.Online, local.Status);
        Assert.Equal("#22c55e", local.StatusColor);
        Assert.Equal(InstanceStatus.Online, online.Status);
        Assert.Equal("#22c55e", online.StatusColor);
        Assert.Equal(InstanceStatus.Offline, offline.Status);
        Assert.Equal("#ef4444", offline.StatusColor);
    }

    [Fact]
    public async Task StatusUpdates_MarshalThroughTheUiDispatcher()
    {
        var dispatched = new List<Action>();
        using var vm = CreateViewModel(
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)),
            uiDispatcher: action =>
            {
                dispatched.Add(action);
                action();
                return true;
            });
        Assert.Null(vm.AddInstance("Rumah", "http://192.168.1.10:4417"));
        var remote = Assert.Single(vm.Items, r => r.Model.Name == "Rumah");

        await vm.RefreshStatusesAsync();

        // One dispatch per probed row: no status update bypasses the dispatcher.
        Assert.Equal(vm.Items.Count, dispatched.Count);
        Assert.Equal(InstanceStatus.Online, remote.Status);

        dispatched.Clear();
        await vm.TestInstanceAsync(remote);
        Assert.Single(dispatched);
    }
}
