using System;
using System.Threading;
using System.Threading.Tasks;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// One instance's live slice of the app: its own service provider (API client
/// and page view models) over the shared settings store and supervisor, plus
/// the SSE stream that keeps those view models fresh while it is active.
/// </summary>
public sealed class InstanceContext : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly ILogger<InstanceContext> _logger;
    private SseClient? _sseClient;
    private string _sseStatus = "connecting";
    private bool _disposed;

    public InstanceContext(ServiceProvider provider, ILogger<InstanceContext> logger)
    {
        _provider = provider;
        _logger = logger;
    }

    public ElingInstance Instance => _provider.GetRequiredService<ElingInstance>();

    public InstanceConnection Connection => _provider.GetRequiredService<InstanceConnection>();

    public ElingApiClient Api => _provider.GetRequiredService<ElingApiClient>();

    public ChatViewModel Chat => _provider.GetRequiredService<ChatViewModel>();

    public FoldersViewModel Folders => _provider.GetRequiredService<FoldersViewModel>();

    public CodebaseViewModel Codebase => _provider.GetRequiredService<CodebaseViewModel>();

    public ApprovalsViewModel Approvals => _provider.GetRequiredService<ApprovalsViewModel>();

    public ToolsViewModel Tools => _provider.GetRequiredService<ToolsViewModel>();

    public DatabasesViewModel Databases => _provider.GetRequiredService<DatabasesViewModel>();

    public LogsViewModel Logs => _provider.GetRequiredService<LogsViewModel>();

    public CommitLeaseViewModel CommitLeases => _provider.GetRequiredService<CommitLeaseViewModel>();

    public DocsViewModel Docs => _provider.GetRequiredService<DocsViewModel>();

    public ShellSettingsViewModel Shell => _provider.GetRequiredService<ShellSettingsViewModel>();

    public ShellJobsViewModel ShellJobs => _provider.GetRequiredService<ShellJobsViewModel>();

    public ApikerViewModel Apiker => _provider.GetRequiredService<ApikerViewModel>();

    public JudgeViewModel Judge => _provider.GetRequiredService<JudgeViewModel>();

    public HostBrowseViewModel HostBrowse => _provider.GetRequiredService<HostBrowseViewModel>();

    public MemoryViewModel Memory => _provider.GetRequiredService<MemoryViewModel>();

    public AuditTrailViewModel Audit => _provider.GetRequiredService<AuditTrailViewModel>();

    public HomeViewModel Home => _provider.GetRequiredService<HomeViewModel>();

    public string SseStatus => _sseStatus;

    public event Action<string>? SseStatusChanged;

    /// <summary>
    /// Resolves this instance's address (spawning the backend only for the
    /// local instance) and opens its SSE stream, wiring the topics to this
    /// context's view models.
    /// </summary>
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_sseClient is not null)
        {
            return;
        }

        var address = await Connection.ResolveAsync(Instance.IsLocal, cancellationToken).ConfigureAwait(false);
        if (address is null)
        {
            _logger.LogWarning("Instance {Instance} has no usable address; SSE is not started", Instance.Id);
            return;
        }

        var sse = new SseClient(address, _provider.GetRequiredService<ILogger<SseClient>>(), Api.HttpClientFactory);
        sse.OnMemoryChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = Memory.LoadMemoriesAsync());
        sse.OnRuntimesChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _ = Folders.LoadAsync();
                _ = Codebase.RefreshAsync();
                _ = Memory.LoadWorkspacesAsync();
            });
        sse.OnCodebaseChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _ = Folders.LoadAsync();
                _ = Codebase.RefreshAsync();
            });
        // The audit store watcher broadcasts per trail when its JSONL grows,
        // from whichever process wrote it - so the audit page refetches on
        // exactly the signal the dashboard page listens to.
        sse.OnAuditChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                _ = Audit.RefreshLiveAsync();
            });
        sse.OnMemoryChanged += RefreshHome;
        sse.OnRuntimesChanged += RefreshHome;
        sse.OnCodebaseChanged += RefreshHome;
        sse.OnAuditChanged += RefreshHome;
        sse.OnStatusChanged += status => Avalonia.Threading.Dispatcher.UIThread.Post(() => Home.SetStreamStatus(status));
        sse.OnStatusChanged += status => Avalonia.Threading.Dispatcher.UIThread.Post(() => Audit.SetStreamStatus(status));
        sse.OnStatusChanged += status =>
        {
            _sseStatus = status;
            SseStatusChanged?.Invoke(status);
        };

        _sseClient = sse;
        sse.Start();
    }

    private void RefreshHome() => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = Home.ScheduleReloadAsync());

    /// <summary>Stops and disposes the SSE stream; the view models stay alive.</summary>
    public Task DeactivateAsync()
    {
        var sse = _sseClient;
        _sseClient = null;
        sse?.Stop();
        sse?.Dispose();
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        DeactivateAsync().GetAwaiter().GetResult();
        _provider.Dispose();
    }
}
