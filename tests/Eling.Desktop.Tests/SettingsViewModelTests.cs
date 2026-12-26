using System.Net;
using System.Net.Http;
using Eling.Desktop.Models;
using Eling.Desktop.Services;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Desktop.Tests;

/// <summary>The Settings page around the provider list: desktop settings, instances, logs, and switching the instance.</summary>
[Collection(UserScopeCollection.Name)]
public sealed class SettingsViewModelTests : IDisposable
{
    private readonly string _scopeDir = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}");
    private readonly string? _previousScope = Environment.GetEnvironmentVariable("ELING_USER_SCOPE");
    private readonly List<InstancesViewModel> _instances = [];

    public SettingsViewModelTests()
    {
        Directory.CreateDirectory(_scopeDir);
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _scopeDir);
    }

    public void Dispose()
    {
        foreach (var instances in _instances)
        {
            instances.Dispose();
        }

        _instances.Clear();
        Environment.SetEnvironmentVariable("ELING_USER_SCOPE", _previousScope);
        if (Directory.Exists(_scopeDir))
            Directory.Delete(_scopeDir, recursive: true);
    }

    private sealed class FakeLocalBackend : ILocalBackend
    {
        public Task<string?> ProbeAsync(int[] ports, CancellationToken ct)
            => Task.FromResult<string?>("http://127.0.0.1:4417");

        public Task<string> EnsureRunningAsync(CancellationToken ct)
            => Task.FromResult("http://127.0.0.1:4417");
    }

    private static DesktopSettingsStore CreateStore() => new(NullLogger<DesktopSettingsStore>.Instance);

    private InstancesViewModel CreateInstances(DesktopSettingsStore settings)
    {
        var instances = new InstancesViewModel(
            settings,
            new FakeLocalBackend(),
            NullLogger<InstancesViewModel>.Instance,
            () => new HttpClient(new ProviderTestBackend()),
            action =>
            {
                action();
                return true;
            });
        _instances.Add(instances);
        return instances;
    }

    private sealed class FakeToasts : INativeToastService
    {
        public bool IsSupported => true;

        public event Action? Clicked
        {
            add { }
            remove { }
        }

        public Task CheckAsync() => Task.CompletedTask;

        public Task<string?> ShowAsync(string title, string message) => Task.FromResult<string?>(null);
    }

    private SettingsViewModel CreateViewModel(ProviderTestBackend backend)
    {
        var settings = CreateStore();
        var instances = CreateInstances(settings);
        var active = new SettingsInstance(instances.ActiveRow!.Model.Id, backend.CreateApi());
        return new SettingsViewModel(() => active, instances, settings, NullLogger<SettingsViewModel>.Instance, new FakeToasts());
    }

    [Fact]
    public async Task CloseToTray_LoadsStoredValue_AndPersistsBothDirections()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        await vm.LoadAsync();
        Assert.False(vm.IsCloseToTray);

        vm.ToggleCloseToTray();
        Assert.True(vm.IsCloseToTray);
        Assert.True(CreateStore().GetCloseToTray());

        // The original bug: the second change never reached the store.
        vm.ToggleCloseToTray();
        Assert.False(vm.IsCloseToTray);
        Assert.False(CreateStore().GetCloseToTray());
    }

    [Fact]
    public void AFailedWrite_IsShownBesideTheControl_UntilItWorks()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        var file = Directory.GetFiles(_scopeDir, "desktop-settings.json", SearchOption.AllDirectories).Single();
        var stored = File.ReadAllText(file);
        File.Delete(file);
        // A folder in place of the file refuses the write on every system.
        Directory.CreateDirectory(file);

        vm.AutoForNewChats();
        vm.ToggleCloseToTray();
        vm.ToggleOsToast();

        Assert.True(vm.IsAskApproval);
        Assert.False(vm.IsCloseToTray);
        Assert.False(vm.IsOsToastEnabled);
        ControlMessage[] messages = [vm.ApprovalMessage, vm.CloseToTrayMessage, vm.OsToastMessage];
        Assert.All(messages, message => Assert.True(message.IsError && message.Text.StartsWith("Not saved")));

        Directory.Delete(file);
        File.WriteAllText(file, stored);
        vm.AutoForNewChats();
        vm.ToggleCloseToTray();
        vm.ToggleOsToast();

        Assert.True(vm.IsAutoApproval && vm.IsCloseToTray && vm.IsOsToastEnabled);
        Assert.All(messages, message => Assert.False(message.HasText));
    }

    [Fact]
    public async Task TheInstallation_NamesTheInstance_AndIsFollowedOnlyWhileThePageIsShown()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        vm.SetShown(true);
        await vm.LoadAsync();

        Assert.True(vm.Providers!.IsShown);
        Assert.Equal($"Installs Claude Code on {vm.InstanceName}", vm.Providers.Install.HintText);

        vm.SetShown(false);
        Assert.False(vm.Providers.IsShown);
    }

    [Fact]
    public void ApprovalDefault_IsAsk_UntilChanged()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        Assert.True(vm.IsAskApproval);

        vm.AutoForNewChats();

        Assert.True(vm.IsAutoApproval);
        Assert.True(CreateStore().GetAutoApprovalForNewChats());
        vm.AskForNewChats();
        Assert.False(CreateStore().GetAutoApprovalForNewChats());
    }

    [Fact]
    public async Task LogFormat_AppliesAtOnce_AndGoesBackWhenRefused()
    {
        var backend = new ProviderTestBackend { LogFormat = "jsonl" };
        var vm = CreateViewModel(backend);
        await vm.LoadAsync();
        var logs = vm.Logs!;
        Assert.True(logs.IsJsonl);

        await logs.UseText();
        Assert.True(logs.IsText);
        Assert.Equal("text", backend.LogFormat);
        Assert.False(logs.Message.IsError);

        backend.Override = (_, _) => ProviderTestBackend.Failure(HttpStatusCode.InternalServerError, "refused");
        await logs.UseJsonl();
        Assert.True(logs.IsText);
        Assert.True(logs.Message.IsError);
    }

    [Fact]
    public async Task SwitchingTheInstance_ReplacesItsSections_AndIgnoresItsLateAnswer()
    {
        var first = new ProviderTestBackend { LogFormat = "jsonl" };
        first.Add("a", "From the first");
        var second = new ProviderTestBackend();
        second.Add("b", "From the second");
        var settings = CreateStore();
        var instances = CreateInstances(settings);
        Assert.Null(instances.TryAdd("Office PC", "192.168.1.10:4417"));
        var active = new SettingsInstance(instances.Items[0].Model.Id, first.CreateApi());
        var vm = new SettingsViewModel(() => active, instances, settings, NullLogger<SettingsViewModel>.Instance);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Delay = _ => gate.Task;

        var slow = vm.LoadAsync();
        active = new SettingsInstance(instances.Items[1].Model.Id, second.CreateApi());
        await vm.LoadAsync();
        gate.SetResult();
        await slow;

        Assert.Equal("From the second", Assert.Single(vm.Providers!.Rows).Name);
        Assert.True(vm.Logs!.IsText);
        Assert.Equal("Office PC", vm.InstanceName);
        Assert.Contains("Office PC", vm.ProvidersIntro);
    }

    [Fact]
    public async Task ReloadingTheSameInstance_KeepsAnOpenForm()
    {
        var backend = new ProviderTestBackend();
        backend.Add("a", "A");
        var vm = CreateViewModel(backend);
        await vm.LoadAsync();
        var row = vm.Providers!.Rows[0];
        row.ToggleEdit();
        row.EditName = "Half typed";

        await vm.LoadAsync();

        Assert.Same(row, vm.Providers!.Rows[0]);
        Assert.Equal("Half typed", row.EditName);
        Assert.True(row.IsEditing);
    }

    [Fact]
    public void AddInstance_ShowsTheErrorBesideItsOwnForm()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        vm.ToggleAddInstance();
        // The catalog always starts with the local "This PC" row.
        vm.NewInstanceName = "this pc";
        vm.NewInstanceAddress = "192.168.1.20:4417";

        vm.AddInstance();

        Assert.True(vm.AddInstanceMessage.IsError);
        Assert.False(vm.InstanceAddedMessage.HasText);
        Assert.Contains("name", vm.AddInstanceMessage.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", vm.Instances.AddError);
        Assert.Single(vm.Instances.Items);

        vm.NewInstanceName = "Office PC";
        vm.AddInstance();
        Assert.False(vm.IsAddingInstance);
        Assert.Equal(2, vm.Instances.Items.Count);
    }

    [Fact]
    public async Task InstanceRow_ShowsItsOwnResults_AndRemoveAsksFirst()
    {
        var vm = CreateViewModel(new ProviderTestBackend());
        Assert.Null(vm.Instances.TryAdd("Office PC", "192.168.1.10:4417"));
        var local = vm.Instances.Items[0];
        var office = vm.Instances.Items[1];
        await vm.LoadAsync();

        await vm.Instances.ShowTestAsync(office);
        Assert.StartsWith("Offline", office.Message.Text);
        Assert.False(local.Message.HasText);

        vm.Instances.StartRename(local);
        local.RenameText = "office pc";
        vm.RenameInstance(local);
        Assert.True(local.Message.IsError);
        Assert.True(local.IsRenaming);
        local.RenameText = "Laptop";
        vm.RenameInstance(local);
        Assert.Equal("Laptop", vm.InstanceName);

        Assert.False(local.CanRemove);
        vm.Instances.AskRemove(office);
        Assert.Equal(2, vm.Instances.Items.Count);
        vm.Instances.ConfirmRemove(office);
        Assert.Same(local, Assert.Single(vm.Instances.Items));
    }
}
