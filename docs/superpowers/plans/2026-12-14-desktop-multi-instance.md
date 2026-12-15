# Desktop Multi-Instance Backends Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Let Eling Desktop register several Eling backends ("instances") stored client-side, keep each opened instance's UI state alive, and switch between them from the sidebar.

**Architecture:** `InstancesViewModel` owns the persisted catalog (name + address per instance, one active id, per-instance UI state) and an eager `InstanceConnection` per entry. `MainViewModel` stays the shell and drives an `InstanceContextFactory`, which builds one child `ServiceProvider` per opened instance holding that instance's `ElingApiClient`, page view models and SSE client. `MainWindow` rebinds its panels to the active context on switch.

**Tech Stack:** .NET 10, Avalonia 12.2.1, ReactiveUI.Avalonia.Reactive 12.1.9, Microsoft.Extensions.DependencyInjection 10.0.13, xUnit 2.9.3.

**Spec:** `docs/superpowers/specs/2026-12-13-desktop-multi-instance-design.md`

## Global Constraints

- No backend changes. Instances are a desktop concept.
- Desktop change-notifying types derive from `ReactiveObject`; never hand-roll `INotifyPropertyChanged` (`DesktopTypes_DoNotHandRollChangeNotification` convention test).
- Multi-parameter records are chopped one parameter per line; no `ValueTuple` returns in new code (`CodeOrganizationConventionTests`).
- Every catch block logs; silent catches fail review, tests included.
- Every persisted JSON document is written indented through `JsonDefaults.Shared`.
- Any test that touches `ELING_USER_SCOPE` joins `[Collection(UserScopeCollection.Name)]`.
- Local backend discovery keeps today's behaviour: probe `4417`, then `4317`, spawn only when neither answers and only for the local instance.
- Shared checkout: never stage files you did not change. Take the commit lease (`commit_lease`) before the first `git add` and before every `git commit`, and release it after. One short conventional commit line per task.
- Commands: `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` and `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~<Class>"`.

## Review Focus

Likely to bite a real user even though the spec is silent; each gets a test in its owning task.

1. Two Eling processes writing `desktop-settings.json` at once (Task 2): each setter must re-read before writing, so a window move never drops a just-added instance.
2. An address with a path prefix, `https://host/eling` (Tasks 1 and 5): the prefix must survive normalization and every relative API call.
3. A hand-edited document with a dangling `activeInstanceId` or unparsable instance URL (Task 2): startup falls back to the first valid instance instead of crashing.
4. IPv6 literal addresses, `http://[::1]:4417` (Task 1): accepted and kept bracketed.
5. Removing an instance whose context is open (Task 5): the context is disposed exactly once and a second removal is a no-op.

---

### Task 1: Instance descriptor and URL normalization

**Files:**
- Create: `src/desktop/Eling.Desktop/Models/ElingInstance.cs`
- Create: `src/desktop/Eling.Desktop/Services/InstanceUrl.cs`
- Test: `tests/Eling.Desktop.Tests/InstanceUrlTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record ElingInstance(string Id, string Name, string? Url)` with `public bool IsLocal => string.IsNullOrWhiteSpace(Url);`
  - `public static class InstanceUrl`
    - `public static bool TryNormalize(string? input, out string normalized, out string? error)`
    - `public static string SuggestName(string normalizedUrl)`

**Rules:** trim the input; empty is rejected with `"Address is required."`; prepend `http://` when no scheme is present; accept only `http`/`https` with a non-empty host; keep port and path; strip one trailing `/`. `SuggestName` returns `Uri.Host`.

- [x] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData("192.168.1.10:4417", "http://192.168.1.10:4417")]
[InlineData("http://192.168.1.10:4417/", "http://192.168.1.10:4417")]
[InlineData("https://eling.example.com/api/", "https://eling.example.com/api")]
[InlineData("http://[::1]:4417", "http://[::1]:4417")]
public void TryNormalize_AcceptsAndNormalizes(string input, string expected)

[Theory]
[InlineData("")]
[InlineData("   ")]
[InlineData("ftp://host")]
[InlineData("http://")]
[InlineData("not a url")]
public void TryNormalize_RejectsWithMessage(string input)

[Fact]
public void SuggestName_UsesHost() // "http://192.168.1.10:4417" -> "192.168.1.10"
```

- [x] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj --filter "FullyQualifiedName~InstanceUrlTests"`
Expected: FAIL, type does not exist.

- [x] **Step 3: Implement `ElingInstance` and `InstanceUrl`.**

- [x] **Step 4: Run to verify they pass**

Run the same filter. Expected: PASS.

- [x] **Step 5: Commit** `feat(desktop): instance descriptor and url normalization`

---

### Task 2: Settings store - instances, migration, per-instance UI state

**Files:**
- Modify: `src/desktop/Eling.Desktop/Services/DesktopSettingsStore.cs`
- Modify: `tests/Eling.Desktop.Tests/DesktopSettingsStoreTests.cs`

**Interfaces:**
- Consumes: `ElingInstance`, `InstanceUrl` (Task 1).
- Produces on `DesktopSettingsStore`:
  - `public IReadOnlyList<ElingInstance> GetInstances()` - migrates on first read and persists once.
  - `public string GetActiveInstanceId()` - resolves a dangling id to the first instance.
  - `public void SaveInstances(IReadOnlyList<ElingInstance> instances, string activeInstanceId)`
  - `public InstanceUiState? GetInstanceUiState(string instanceId)`
  - `public void SetInstanceUiState(string instanceId, InstanceUiState state)`
  - `public sealed record InstanceUiState(MemoryUiState? MemoryUi, WorkspaceSortState? WorkspaceSort, CodebaseUiState? CodebaseUi, WorkspaceGroupMode? WorkspaceGroupMode)` - one parameter per line in code.

**Document shape (fields appended to the existing private `SettingsDocument`):** `List<ElingInstance>? Instances`, `string? ActiveInstanceId`, `Dictionary<string, InstanceUiState>? InstanceUiStates`.

**Migration (idempotent, runs inside the read path):**

1. Seed the local instance `"This PC"` with a new ULID and `Url = null`.
2. When the legacy `backendUrl` is non-empty and normalizes, append an instance named `InstanceUrl.SuggestName(url)`.
3. Set `ActiveInstanceId` to the local instance.
4. Move the legacy top-level UI state (`MemoryUi`, `WorkspaceSort`, `CodebaseUi`, `WorkspaceGroupMode`) into `InstanceUiStates[local.Id]`.
5. Persist the migrated document once; keep the legacy fields in the file untouched and stop reading them afterwards.

**Transitional delegation (removed in Task 8):** the existing `GetMemoryUiState`/`SetMemoryUiState`, `GetWorkspaceSort`/`SetWorkspaceSort`, `GetCodebaseUiState`/`SetCodebaseUiState`, `GetWorkspaceGroupMode`/`SetWorkspaceGroupMode` delegate to the active instance's entry, so the tree keeps building and behaving until call sites pass an instance id explicitly.

- [x] **Step 1: Write the failing tests** in `DesktopSettingsStoreTests`:

```csharp
[Fact]
public void Instances_MigratesLegacyBackendUrlAndUiState()
// SetBackendUrl("http://192.168.1.10:4417") + SetMemoryUiState(...) on a fresh store,
// then a new store: GetInstances() == [local "This PC", "192.168.1.10"],
// GetActiveInstanceId() == local id,
// GetInstanceUiState(localId)!.MemoryUi is not null.

[Fact]
public void Instances_FirstRun_HasOnlyThisPc()

[Fact]
public void Instances_RoundTrip_AndActiveId()
// SaveInstances([local, remote], remoteId) then a new store returns the same.

[Fact]
public void ActiveInstanceId_Dangling_FallsBackToFirst()

[Fact]
public void Instances_UnparsableLegacyUrl_IsSkipped()
// SetBackendUrl("not a url") before migration; only the local entry survives.

[Fact]
public void TwoWriters_KeepEachOthersFields()
// storeA.SetCloseToTray(false); storeB.SaveWindowBounds(...);
// a third store sees both (every write re-reads the document).
```

- [x] **Step 2: Run** `--filter "FullyQualifiedName~DesktopSettingsStoreTests"` → FAIL.
- [x] **Step 3: Implement** the new record fields, the migration, the new accessors and the transitional delegation.
- [x] **Step 4: Run** → PASS, including the pre-existing tests.
- [x] **Step 5: Commit** `feat(desktop): persist instances and per-instance ui state`

---

### Task 3: Probe-only local backend and `InstanceConnection`

**Files:**
- Create: `src/desktop/Eling.Desktop/Services/ILocalBackend.cs`
- Create: `src/desktop/Eling.Desktop/Services/InstanceStatus.cs`
- Create: `src/desktop/Eling.Desktop/Services/InstanceConnection.cs`
- Modify: `src/desktop/Eling.Desktop/Services/BackendSupervisor.cs`
- Test: `tests/Eling.Desktop.Tests/InstanceConnectionTests.cs`

**Interfaces:**
- Produces:

```csharp
public interface ILocalBackend
{
    Task<string?> ProbeAsync(int[] ports, CancellationToken cancellationToken);
    Task<string> EnsureRunningAsync(CancellationToken cancellationToken);
}

public enum InstanceStatus { Unknown, Online, Offline }

public sealed class InstanceConnection : IDisposable
{
    public InstanceConnection(ElingInstance instance, ILocalBackend localBackend, Func<HttpClient>? httpClientFactory = null);
    public ElingInstance Instance { get; }
    public string? BaseUrl { get; }
    public InstanceStatus Status { get; }
    public event Action? StatusChanged;
    public Task<string?> ResolveAsync(bool allowSpawn, CancellationToken cancellationToken = default);
    public Task<InstanceStatus> ProbeAsync(CancellationToken cancellationToken = default);
}
```

**Behaviour:**
- `BackendSupervisor` implements `ILocalBackend`: `ProbeAsync` is the existing health loop over the given ports with no spawn side effect; `EnsureRunningAsync` keeps the current `EnsureBackendRunningAsync` behaviour (probe `[4417, 4317]`, spawn, poll) and reuses `ProbeAsync`.
- Remote instance: `ResolveAsync` returns its normalized `Url`; `ProbeAsync` calls `GET {url}/health` with a 3 s timeout and maps 2xx to `Online`, anything else to `Offline`.
- Local instance: `ResolveAsync(allowSpawn: true)` calls `ILocalBackend.EnsureRunningAsync`; `allowSpawn: false` and every `ProbeAsync` call use `ILocalBackend.ProbeAsync([4417, 4317])` only.
- `BaseUrl` is the last resolved address; `StatusChanged` fires when `Status` changes.

- [x] **Step 1: Write the failing tests**

```csharp
[Fact]
public async Task Remote_Probe_200_IsOnline_And_ResolvesItsUrl()

[Fact]
public async Task Remote_Probe_500_IsOffline()

[Fact]
public async Task Local_Probe_NeverSpawns()
// fake ILocalBackend records calls; ProbeAsync -> ProbeAsync only, EnsureCalls empty.

[Fact]
public async Task Local_Resolve_WithSpawn_EnsuresRunning()
// ResolveAsync(allowSpawn: true) -> EnsureCalls == 1.

[Fact]
public async Task Local_Resolve_WithoutSpawn_ProbesOnly()
```

Fake local backend:

```csharp
private sealed class FakeLocalBackend : ILocalBackend
{
    public int EnsureCalls;
    public string? ProbeResult = "http://127.0.0.1:4417";
    public Task<string?> ProbeAsync(int[] ports, CancellationToken ct)
        => Task.FromResult(ProbeResult);
    public Task<string> EnsureRunningAsync(CancellationToken ct)
    {
        EnsureCalls++;
        return Task.FromResult(ProbeResult ?? "http://127.0.0.1:4417");
    }
}
```

Remote tests use the `StubHandler : HttpMessageHandler` pattern from `SettingsViewModelTests` with `() => new HttpClient(handler)`.

- [x] **Step 2: Run** `--filter "FullyQualifiedName~InstanceConnectionTests"` → FAIL.
- [x] **Step 3: Implement** `ILocalBackend`, `InstanceStatus`, `InstanceConnection`; make `BackendSupervisor` implement the interface without changing its spawn behaviour.
- [x] **Step 4: Run** → PASS. Also run the existing `SseClientTests`/`SseStreamTests` to confirm nothing around the supervisor broke.
- [x] **Step 5: Commit** `feat(desktop): probe-only local backend and instance connection`

---

### Task 4: Instances catalog view model

**Files:**
- Create: `src/desktop/Eling.Desktop/Models/InstanceRowViewModel.cs`
- Create: `src/desktop/Eling.Desktop/ViewModels/InstancesViewModel.cs`
- Test: `tests/Eling.Desktop.Tests/InstancesViewModelTests.cs`

**Interfaces:**
- Consumes: `DesktopSettingsStore` (Task 2), `InstanceConnection`/`ILocalBackend` (Task 3).
- Produces:

```csharp
public sealed class InstanceRowViewModel : ReactiveObject
{
    public ElingInstance Model { get; }
    public string Name { get; }
    public string AddressDisplay { get; }   // "This PC" for the local row, the url otherwise
    public InstanceStatus Status { get; }
    public string StatusColor { get; }      // "#22c55e" / "#ef4444" / "#6b7280"
    public bool IsActive { get; }
    public InstanceConnection Connection { get; }
}

public sealed class InstancesViewModel : ReactiveObject, IDisposable
{
    public InstancesViewModel(
        DesktopSettingsStore settings,
        ILocalBackend localBackend,
        ILogger<InstancesViewModel> logger,
        Func<HttpClient>? httpClientFactory = null);

    public ObservableCollection<InstanceRowViewModel> Items { get; }
    public InstanceRowViewModel? ActiveRow { get; }
    public bool IsAddFormOpen { get; set; }
    public string NewInstanceName { get; set; }
    public string NewInstanceAddress { get; set; }
    public string AddError { get; }
    public string RenameText { get; set; }
    public string RenameError { get; }
    public event Action<InstanceRowViewModel>? ActiveChanged;

    public string? AddInstance(string name, string address);       // null = ok
    public string? RenameInstance(InstanceRowViewModel row, string name);
    public string? RemoveInstance(InstanceRowViewModel row);       // null = ok
    public void Activate(InstanceRowViewModel row);
    public Task<string> TestInstanceAsync(InstanceRowViewModel row);
    public Task RefreshStatusesAsync(CancellationToken cancellationToken = default);
}
```

**Rules:** name required, trimmed, unique case-insensitive, max 64; address required for new rows, normalized via `InstanceUrl`, unique; the local row cannot be removed (`"This PC cannot be removed."`); removing the active row activates the first remaining row; every mutation persists via `SaveInstances`. Adding never activates. `RefreshStatusesAsync` probes all connections and updates rows.

- [x] **Step 1: Write the failing tests** (`InstancesViewModelTests`, `[Collection(UserScopeCollection.Name)]`, temp `ELING_USER_SCOPE`, fake `ILocalBackend`, stub handler):

```csharp
[Fact] public void AddInstance_Persists_AndAppears()
[Fact] public void AddInstance_Rejects_DuplicateName_DuplicateUrl_InvalidUrl()
[Fact] public void LocalRow_CannotBeRemoved()
[Fact] public void RemoveActive_ActivatesFirstRemaining()
[Fact] public void Activate_RaisesActiveChanged_AndPersists()
[Fact] public async Task RefreshStatuses_MapsOnlineAndOffline()
```

- [x] **Step 2: Run** `--filter "FullyQualifiedName~InstancesViewModelTests"` → FAIL.
- [x] **Step 3: Implement** both classes; commands on the view model are thin wrappers over the methods.
- [x] **Step 4: Run** → PASS.
- [x] **Step 5: Commit** `feat(desktop): instances catalog view model`

---

### Task 5: Per-instance service provider and context factory

**Files:**
- Create: `src/desktop/Eling.Desktop/Services/InstanceAddress.cs`
- Create: `src/desktop/Eling.Desktop/Services/InstanceContext.cs`
- Create: `src/desktop/Eling.Desktop/Services/InstanceContextFactory.cs`
- Test: `tests/Eling.Desktop.Tests/InstanceContextFactoryTests.cs`

**Interfaces:**
- Consumes: `InstanceConnection`, `ElingApiClient`, the page view models.
- Produces:

```csharp
public sealed class InstanceAddress(InstanceConnection connection)
{
    public string Current => connection.BaseUrl ?? "http://127.0.0.1:4417";
}

public sealed class InstanceContext : IDisposable
{
    public ElingInstance Instance { get; }
    public InstanceConnection Connection { get; }
    public ElingApiClient Api { get; }
    public MemoryViewModel Memory { get; }
    public ChatViewModel Chat { get; }
    public FoldersViewModel Folders { get; }
    public CodebaseViewModel Codebase { get; }
    public ApprovalsViewModel Approvals { get; }
    public ToolsViewModel Tools { get; }
    public HostBrowseViewModel HostBrowse { get; }
    public string SseStatus { get; }
    public event Action<string>? SseStatusChanged;
    public Task ActivateAsync(CancellationToken cancellationToken = default);   // resolve address, start SSE
    public Task DeactivateAsync();                                              // stop SSE
    public void Dispose();
}

public sealed class InstanceContextFactory(
    DesktopSettingsStore settings,
    BackendSupervisor supervisor,
    ILoggerFactory loggerFactory)
{
    public InstanceContext GetOrCreate(ElingInstance instance, InstanceConnection connection);
    public InstanceContext? Get(string instanceId);
    public void Remove(string instanceId);
    public void DisposeAll();
}
```

**Implementation decision (deviation recorded in the spec):** instead of a mutable `IServiceScope` holder, each context owns a child `ServiceProvider` built from its own `ServiceCollection` - the same isolation, but the instance descriptor, connection and address are ordinary registrations. The child collection registers: `ElingInstance`, `InstanceConnection`, `InstanceAddress`, `DesktopSettingsStore`, `BackendSupervisor`, `ILoggerFactory`, `ILogger<>` → `Logger<>`, `ElingApiClient` (`() => address.Current`), `MemoryViewModel`, `ChatViewModel`, `FoldersViewModel`, `CodebaseFileViewModel`, `CodebaseViewModel`, `ApprovalsViewModel`, `ToolsViewModel`, `HostBrowseViewModel` - all as singletons of that provider. `InstanceContext` resolves them from the provider. The shared services (`DesktopSettingsStore`, `BackendSupervisor`, `ILoggerFactory`) are registered as existing instances: a container never disposes an instance it did not create, so removing one instance can never dispose the shared supervisor.

**SSE ownership:** `ActivateAsync` resolves the address with spawn allowed for the local instance, creates `SseClient` for it, wires the events to this instance's view models (`memory` → `Memory.LoadMemoriesAsync()`, `runtimes`/`codebase` → `Folders.LoadAsync()` + `Codebase.RefreshAsync()`), and starts it. `DeactivateAsync` stops and disposes the stream. `SseStatusChanged` forwards the stream status.

- [x] **Step 1: Write the failing tests** (no SSE start in these tests):

```csharp
[Fact] public void GetOrCreate_ReturnsSameContext_ForSameInstance()
[Fact] public void Api_IsOneClient_PerContext_AndUsesTheConnectionAddress()
// connection.BaseUrl set via ResolveAsync against a fake local backend;
// context.Api.BaseUrl == "http://127.0.0.1:4417".
[Fact] public async Task Api_KeepsAPathPrefix_OnRelativeCalls()
// base "https://host/eling" + stub handler: a GetProviderAsync() call captures a
// request whose AbsolutePath starts with "/eling/", never "/api/".
[Fact] public void TwoInstances_GetDifferentApiClients()
[Fact] public void Remove_DisposesOnce_SecondRemoveIsNoOp()
// GetOrCreate, Remove, Remove again (no throw), factory.Get(id) == null.
```

Construct the factory with a temp `ELING_USER_SCOPE` store, `new BackendSupervisor(NullLogger...)` and a `LoggerFactory`.

- [x] **Step 2: Run** `--filter "FullyQualifiedName~InstanceContextFactoryTests"` → FAIL.
- [x] **Step 3: Implement** the three classes. Resolve page view models lazily through properties (`=> _provider.GetRequiredService<T>()`) so building a context constructs no page view model.
- [x] **Step 4: Run** → PASS.
- [x] **Step 5: Commit** `feat(desktop): per-instance service provider and context factory`

---

### Task 6: Settings page - Instances manager

**Files:**
- Modify: `src/desktop/Eling.Desktop/ViewModels/SettingsViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/SettingsView.axaml`
- Modify: `src/desktop/Eling.Desktop/Program.cs` (register `InstancesViewModel`)
- Modify: `tests/Eling.Desktop.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: `InstancesViewModel` (Task 4).
- Produces:

```csharp
public SettingsViewModel(
    Func<ElingApiClient?> activeApi,
    InstancesViewModel instances,
    DesktopSettingsStore settings,
    ILogger<SettingsViewModel> logger)
```

For this task `Program.cs` passes `() => sp.GetRequiredService<ElingApiClient>()` (the root client); Task 7 changes it to the active context's client. Register `SettingsViewModel` with a factory (`services.AddSingleton<SettingsViewModel>(sp => new SettingsViewModel(...))`) - the container cannot resolve a bare `Func<ElingApiClient?>` parameter.

**Behaviour:**
- The "Backend" card (single Backend URL) is removed.
- New "Instances" card: `ListBox ItemsSource="{Binding Instances.Items}"` with per-row Remove and a rename box (`RenameText`, `RenameError`), plus an add form (`NewInstanceName`, `NewInstanceAddress`, `AddError`), a **Test connection** button using `TestInstanceAsync`, and an Add button.
- The Provider card keeps its fields and now says "Stored on the active instance."; it calls `activeApi()` instead of a stored client.
- `SaveAsync` no longer calls `SetBackendUrl`.

- [x] **Step 1: Update the failing tests** in `SettingsViewModelTests.CreateViewModel`: build the view model with `() => api`, a real `InstancesViewModel` over the temp scope store with a fake local backend, and the existing `StubHandler`. Keep the four existing log-format/close-to-tray tests green; add:

```csharp
[Fact] public void AddInstance_ShowsValidationError_ForDuplicateName()
[Fact] public async Task Save_WritesTheProvider_ToTheActiveApi()
```

- [x] **Step 2: Run** `--filter "FullyQualifiedName~SettingsViewModelTests"` → FAIL.
- [x] **Step 3: Implement** the view-model change and the XAML card.
- [x] **Step 4: Run** → PASS; then `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` → 0 errors.
- [x] **Step 5: Commit** `feat(desktop): instances manager on the settings page`

---

### Task 7: Shell switch - MemoryViewModel extraction, instance switcher, active context

This is the one large task; it swaps the single-backend shell for the multi-instance shell in one step so the app is never left half-wired.

**Files:**
- Create: `src/desktop/Eling.Desktop/ViewModels/MemoryViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/MainViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/FoldersViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/ViewModels/CodebaseViewModel.cs`
- Modify: `src/desktop/Eling.Desktop/Views/MainWindow.axaml`
- Modify: `src/desktop/Eling.Desktop/Views/MainWindow.axaml.cs`
- Modify: `src/desktop/Eling.Desktop/Program.cs`

**Interfaces:**
- Consumes: everything from Tasks 1-6.
- Produces:

```csharp
public class MemoryViewModel : ViewModelBase, IDisposable
{
    public MemoryViewModel(
        ElingApiClient apiClient,
        ElingInstance instance,
        DesktopSettingsStore settingsStore,
        ILogger<MemoryViewModel> logger,
        ILoggerFactory loggerFactory);
    public Task LoadMemoriesAsync();
    public Task LoadWorkspacesAsync();
    // every memory member currently on MainViewModel moves here unchanged
}

// MainViewModel keeps: ActiveSection + Is*Active + ActiveSectionTitle,
// sidebar collapse members, StatusText, IsConnected, SseStatus, ConnectionDetails,
// Instances, ActiveContext, ActiveContextChanged, InitializeAsync, Dispose.
public InstanceContext? ActiveContext { get; }
public event Action? ActiveContextChanged;
public InstancesViewModel Instances { get; }
```

**MainViewModel changes:**
- ctor takes `(InstancesViewModel instances, InstanceContextFactory contexts, ILogger<MainViewModel> logger, ILoggerFactory loggerFactory)`; no `ElingApiClient`, no `BackendSupervisor` (root provider disposes the supervisor).
- subscribes `Instances.ActiveChanged` and `Instances.InstanceRemoved`; on change: `_contexts.GetOrCreate(...)`, deactivate the previous context, `ActivateAsync()` the new one, set `ActiveContext`, forward `SseStatusChanged` into `SseStatus`, raise `ActiveContextChanged`.
- `InitializeAsync` = `await Instances.InitializeAsync()`-equivalent: activate `Instances.ActiveRow`, then `RefreshStatusesAsync()`.
- `ConnectionDetails` comes from `ActiveContext?.Connection`.
- `Dispose` disposes `_contexts` (and therefore every context); `Instances` is disposed by the root provider.

**InstancesViewModel addition:** `public event Action<ElingInstance>? InstanceRemoved;` raised from `RemoveInstance`.

**Page view model changes:**
- `FoldersViewModel`: drop the `MainViewModel?` parameter; its one use only wrote `_mainViewModel.StatusText`, and the view model already owns a bound `StatusText`.
- `CodebaseViewModel`: replace `BackendSupervisor` with `InstanceAddress`; `EnsureRebuildStream` uses `_address.Current` instead of `_backendSupervisor.BaseUrl`.
- UI-state call sites (`Get/SetMemoryUiState`, `Get/SetWorkspaceSort`, `Get/SetCodebaseUiState`, `Get/SetWorkspaceGroupMode`) pass `instance.Id` through the new per-instance accessors; find them with a grep for the eight names.

**MainWindow.axaml:**
- Sidebar `Grid` row definitions become `Auto,Auto,*,Auto`; insert the instance switcher between the brand and the nav: an `ItemsControl` of rows (status `Ellipse` with the row's `StatusColor`, name, active background), `+ Add instance` button, and the inline add form (`NewInstanceName`, `NewInstanceAddress`, `AddError`), all bound to `Instances.*`.
- Header pill text: `{Binding ActiveContext.Instance.Name}` plus `{Binding SseStatus}`.
- `MemoryPanel` (the `Grid`) gets `DataContext="{Binding ActiveContext.Memory}"`; every `$parent[Window].((vm:MainViewModel)DataContext).<memoryMember>` becomes `$parent[Window].((vm:MainViewModel)DataContext).ActiveContext.Memory.<memoryMember>`.
- `SettingsPanel` stays bound to the shell `SettingsViewModel`.

**MainWindow.axaml.cs:**
- ctor keeps its panel lookups but binds `Chat/Folders/Codebase/Approvals/Tools/Memory` from `_viewModel.ActiveContext` in a `BindActiveContext()` method; Settings comes from the root provider.
- subscribes `_viewModel.ActiveContextChanged += BindActiveContext;` and, inside, re-runs `ShowOnly(_currentPanel)` after rebinding (`_currentPanel` replaces the repeated `FindControl` comparisons).
- `ShowOnly` reads panels' view models from `_viewModel.ActiveContext`; the memory case calls `ActiveContext.Memory.LoadMemoriesAsync()`.
- the workspace-refresh wiring moves into `InstanceContext`; the `OpenCodebaseRequested` wiring stays per active context and is re-attached in `BindActiveContext`.

**Program.cs registrations after this task:**
- Root: `BackendSupervisor` (+ `ILocalBackend` alias), `DesktopSettingsStore`, `InstanceContextFactory`, `InstancesViewModel`, `MainViewModel`, `SettingsViewModel`, `MainWindow`.
- Remove from the root: `ElingApiClient`, `ChatViewModel`, `FoldersViewModel`, `CodebaseFileViewModel`, `CodebaseViewModel`, `ApprovalsViewModel`, `ToolsViewModel`, `HostBrowseViewModel` (all now come from the instance provider).
- `SettingsViewModel` factory: `() => sp.GetRequiredService<MainViewModel>().ActiveContext?.Api`.

- [x] **Step 1: Extract `MemoryViewModel`** by moving the memory members out of `MainViewModel` (list, workspace tree, filters, search, dialogs, commands and their fields and helper methods). Keep behaviour identical; no renames beyond `MainViewModel` → `MemoryViewModel` where the member was memory-only.
- [x] **Step 2: Build** `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` → fix binding references until 0 errors.
- [x] **Step 3: Wire contexts and the switcher** as described above.
- [x] **Step 4: Build** → 0 errors.
- [x] **Step 5: Run the full desktop suite** `dotnet test tests/Eling.Desktop.Tests/Eling.Desktop.Tests.csproj` → all green (existing counts included).
- [x] **Step 6: Manual smoke** (see the checklist in Task 8) - at minimum launch the app, confirm the switcher shows "This PC", the memory page lists memories, and adding a second instance switches without a crash.
- [x] **Step 7: Commit** `feat(desktop): multi-instance shell with sidebar switcher`

---

### Task 8: Cleanup and verification

**Files:**
- Modify: `src/desktop/Eling.Desktop/Services/DesktopSettingsStore.cs` (delete the transitional delegating accessors and `SetBackendUrl`)
- Modify: `tests/Eling.Desktop.Tests/DesktopSettingsStoreTests.cs`
- Modify: `docs/superpowers/specs/2026-12-13-desktop-multi-instance-design.md` (record the child-provider deviation)
- Modify: `docs/superpowers/plans/2026-12-14-desktop-multi-instance.md` (tick the steps as they are executed)

**Steps:**
- [x] **Step 1:** Remove the eight delegating UI-state accessors and `SetBackendUrl` from the store; update every remaining call site and test.
- [x] **Step 2:** Run `dotnet build src/desktop/Eling.Desktop/Eling.Desktop.csproj` → 0 errors.
- [x] **Step 3:** Run the full desktop suite → green.
- [x] **Step 4: Manual QA checklist** (QA the desktop build, then rebuild + relaunch it per the standing desktop preference):
  - launch with no settings file: one "This PC" instance, local backend starts as today;
  - add `http://<lan-ip>:4417` of a second machine: dot turns green, switching shows that machine's workspaces and memories;
  - switch back: chat draft and scroll state of the first instance are still there;
  - start a chat turn on instance A, switch to B and back: the turn completed while hidden;
  - kill the remote backend: dot turns red within 30 s, activating shows the error state with Retry;
  - restart the app: the last active instance is restored, and a remote active instance does not spawn the local backend;
  - remove the remote instance: it disappears and its UI state entry is gone from `desktop-settings.json`.
- [x] **Step 5: Commit** `chore(desktop): clean up single-backend leftovers`

---

## Execution notes

- Tasks 1-5 are additive and can be verified independently. Task 6 depends on Task 4. Task 7 depends on Tasks 1-6. Task 8 closes everything.
- Recommended execution: subagent-driven, one fresh implementer and reviewer per task; Tasks 7 and 8 need the whole-context reviewer.
- The pre-commit hook runs the desktop suite for desktop-layer commits; take the commit lease with `ttl_seconds: 1800` for Task 7.

## Execution status (2026-12-15)

All eight tasks were executed and reviewed. Commits: `f6673d6` (1), `3ec0aa1` (2), `5a6c0d0` (3), `38fe802` (4), `7ed5896` (5), `4e87cc9` (6), `5d9bdd2` (7), `7f5d7f1` (8), plus the final-review fix wave `7c38941`.

Parked / known gaps after the final whole-branch review:
- `MainViewModel` switch-path test: parked - the shell file carries another session's in-progress work.
- SSE status can stay "connecting" when address resolution fails: parked - `InstanceContext.cs` carries another session's in-progress work.
- Remaining minor findings are listed in the SDD ledger (`.superpowers/sdd/2026-12-14-desktop-multi-instance/progress.md`).

The fix-wave commit was made through an isolated temporary index (`GIT_INDEX_FILE`) because the shared index held another session's staged files; the shared index was not touched and those files were left exactly as they were.
