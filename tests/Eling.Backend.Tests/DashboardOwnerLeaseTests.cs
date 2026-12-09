using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Eling.Backend.Bootstrap;
using Eling.Core.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Eling.Backend.Tests;

// Touches the machine-global dashboard-owner lease file the lifecycle tests
// spawn real processes against; keep it in the serial process collection.
[Collection("ProcessTests")]
public sealed class DashboardOwnerLeaseTests : IDisposable
{
    private readonly string _root;
    private readonly ManualTimeProvider _clock;

    private string StorePath => Path.Combine(_root, "dashboard-owner-lease.json");

    public DashboardOwnerLeaseTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "eling-dashboard-owner-lease-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        _clock = new ManualTimeProvider(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private DashboardOwnerLeaseStore NewStore() => new(StorePath, _clock);

    private void Seed(params DashboardOwnerLease[] leases)
        => File.WriteAllText(StorePath, JsonSerializer.Serialize(new { leases }, JsonDefaults.Shared));

    [Fact]
    public async Task TryAcquire_FirstWins_SecondGetsNull()
    {
        var store = NewStore();
        var a = await store.TryAcquireAsync(4317, 111, 1000);
        var b = await store.TryAcquireAsync(4317, 222, 2000);
        Assert.NotNull(a);
        Assert.Null(b);
        Assert.Equal(a.LeaseId, (await store.ReadAsync(4317))!.LeaseId);
    }

    [Fact]
    public async Task TryAcquire_ConcurrentCallers_ExactlyOneWins()
    {
        var store = NewStore();
        var attempts = Enumerable.Range(0, 2)
            .Select(i => Task.Run(() => store.TryAcquireAsync(4317, 100 + i, 1000 + i)))
            .ToArray();

        var results = await Task.WhenAll(attempts);

        Assert.Single(results, r => r is not null);
        Assert.Single(results, r => r is null);
        var winner = results.First(r => r is not null)!;
        Assert.Equal(winner.LeaseId, (await store.ReadAsync(4317))!.LeaseId);
    }

    [Fact]
    public async Task TryAcquire_RecordsIdentityAndDefaultTtl()
    {
        var store = NewStore();
        var now = _clock.GetUtcNow();

        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;

        Assert.False(string.IsNullOrWhiteSpace(lease.LeaseId));
        Assert.Equal(4317, lease.Port);
        Assert.Equal(111, lease.ProcessId);
        Assert.Equal(1000, lease.ProcessStartTicks);
        Assert.Equal(now, lease.Since);
        Assert.Equal(now, lease.LastHeartbeat);
        Assert.Equal(30, lease.TtlSeconds);
    }

    [Fact]
    public async Task TryAcquire_CustomTtl_PersistsSecondsAndExpiresAtThatBoundary()
    {
        var store = NewStore();

        var lease = (await store.TryAcquireAsync(4317, 111, 1000, ttlMilliseconds: 5000))!;

        Assert.Equal(5, lease.TtlSeconds);
        _clock.Advance(TimeSpan.FromSeconds(4));
        Assert.NotNull(await store.ReadAsync(4317));
        _clock.Advance(TimeSpan.FromSeconds(2)); // 6 s past the recorded heartbeat
        Assert.Null(await store.ReadAsync(4317));
    }

    [Fact]
    public async Task TryAcquire_DifferentPorts_DoNotConflict()
    {
        var store = NewStore();

        Assert.NotNull(await store.TryAcquireAsync(4317, 111, 1000));
        Assert.NotNull(await store.TryAcquireAsync(4417, 111, 1000));
    }

    [Fact]
    public async Task Heartbeat_OnlyExactHolder_Extends()
    {
        var store = NewStore();
        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
        Assert.False(await store.HeartbeatAsync(lease.LeaseId, 222, 2000));
        Assert.True(await store.HeartbeatAsync(lease.LeaseId, 111, 1000));
    }

    [Fact]
    public async Task Heartbeat_ExactHolder_UpdatesLastHeartbeat()
    {
        var store = NewStore();
        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
        _clock.Advance(TimeSpan.FromSeconds(5));

        Assert.True(await store.HeartbeatAsync(lease.LeaseId, 111, 1000));

        Assert.Equal(_clock.GetUtcNow(), (await store.ReadAsync(4317))!.LastHeartbeat);
    }

    [Fact]
    public async Task ExpiredLease_DeadPid_ReleasedOnNextAcquire()
    {
        var store = NewStore();
        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
        _clock.Advance(TimeSpan.FromSeconds(31));

        var next = await store.TryAcquireAsync(4317, int.MaxValue, 2000);

        Assert.NotNull(next); // int.MaxValue cannot be a live OS PID
    }

    [Fact]
    public async Task ReadAsync_ExpiredRecord_SweepsAndPersistsRemoval()
    {
        var store = NewStore();
        var now = _clock.GetUtcNow();
        var expired = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            111,
            1000,
            now.AddSeconds(-31),
            now.AddSeconds(-31),
            30);
        Seed(expired);

        Assert.Null(await store.ReadAsync(4317));
        Assert.DoesNotContain(expired.LeaseId, File.ReadAllText(StorePath));
    }

    [Fact]
    public async Task ReadAsync_ZeroTicksExpiredLease_KeptUntilHardGrace()
    {
        var store = NewStore();
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        var unknownTicks = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            process.Id,
            0,
            now.AddSeconds(-31),
            now.AddSeconds(-31),
            30);
        Seed(unknownTicks);

        Assert.Equal(unknownTicks.LeaseId, (await store.ReadAsync(4317))!.LeaseId);

        _clock.Advance(TimeSpan.FromSeconds(90)); // 121 s since the last heartbeat
        Assert.Null(await store.ReadAsync(4317));
        Assert.DoesNotContain(unknownTicks.LeaseId, File.ReadAllText(StorePath));
    }

    [Fact]
    public async Task ExpiredLease_LiveOwner_IsKeptUntilHardGrace()
    {
        var store = NewStore();
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        var seeded = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            process.Id,
            process.StartTime.ToUniversalTime().Ticks,
            now.AddSeconds(-31),
            now.AddSeconds(-31),
            30);
        Seed(seeded);

        Assert.Null(await store.TryAcquireAsync(4317, 222, 2000));

        _clock.Advance(TimeSpan.FromSeconds(90)); // 121 s since the last heartbeat
        var replacement = await store.TryAcquireAsync(4317, 222, 2000);
        Assert.NotNull(replacement);
        Assert.NotEqual(seeded.LeaseId, replacement.LeaseId);
    }

    [Fact]
    public async Task HardGrace_LiveLookingLease_ReleasedAndReplaced()
    {
        var store = NewStore();
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        var seeded = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            process.Id,
            process.StartTime.ToUniversalTime().Ticks,
            now.AddSeconds(-121),
            now.AddSeconds(-121),
            30);
        Seed(seeded);

        var replacement = await store.TryAcquireAsync(4317, 222, 2000);

        Assert.NotNull(replacement);
        Assert.NotEqual(seeded.LeaseId, replacement.LeaseId);
        Assert.Equal(replacement.LeaseId, (await store.ReadAsync(4317))!.LeaseId);
    }

    [Fact]
    public async Task Release_WrongPid_ReturnsFalse_AndRightPidRemovesLease()
    {
        var store = NewStore();
        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;

        Assert.False(await store.ReleaseAsync(lease.LeaseId, 222));
        Assert.NotNull(await store.ReadAsync(4317));
        Assert.True(await store.ReleaseAsync(lease.LeaseId, 111));
        Assert.Null(await store.ReadAsync(4317));
        Assert.False(await store.ReleaseAsync(lease.LeaseId, 111));
    }

    [Fact]
    public async Task CorruptFile_IsTreatedAsEmpty()
    {
        var store = NewStore();
        await File.WriteAllTextAsync(StorePath, "{not json");
        Assert.Null(await store.ReadAsync(4317));
        Assert.NotNull(await store.TryAcquireAsync(4317, 111, 1000));
    }

    [Fact]
    public async Task ReadAsync_IoFailure_Propagates()
    {
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            readFile: _ => throw new IOException("transient lease file read failure"));

        await Assert.ThrowsAsync<IOException>(() => store.ReadAsync(4317));
    }

    [Fact]
    public async Task TryAcquireAsync_IoFailure_DoesNotOverwriteTheIncumbent()
    {
        var store = NewStore();
        var incumbent = (await store.TryAcquireAsync(4317, 111, 1000))!;
        var failingReader = new DashboardOwnerLeaseStore(
            StorePath,
            readFile: _ => throw new IOException("transient lease file read failure"));

        await Assert.ThrowsAsync<IOException>(() => failingReader.TryAcquireAsync(4317, 222, 2000));

        var current = await store.ReadAsync(4317);
        Assert.NotNull(current);
        Assert.Equal(incumbent.LeaseId, current!.LeaseId);
        Assert.Equal(111, current.ProcessId);
    }

    [Fact]
    public async Task WaitForLeaseAsync_ReadFailure_StaysInTheWaitLoop()
    {
        var reads = 0;
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            readFile: _ =>
            {
                Interlocked.Increment(ref reads);
                throw new IOException("transient lease file read failure");
            });
        using var cts = new CancellationTokenSource();
        var method = typeof(HttpLoop).GetMethod(
            "WaitForLeaseAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var wait = (Task)method.Invoke(
            null, [4317, TimeSpan.FromMilliseconds(20), NullLogger.Instance, store, cts.Token])!;

        await Task.Delay(200);
        Assert.False(wait.IsCompleted,
            "A failed lease read must not release the peer into the acquire loop.");
        cts.Cancel();
        await wait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(reads >= 3, $"Expected repeated polls while the read failed, saw {reads}.");
    }

    [Fact]
    public async Task WaitForLease_LiveHolder_ReportsStillWaitingAtInformationNotWarning()
    {
        // Waiting behind a live owner is a follower's normal state, not a fault.
        var store = new DashboardOwnerLeaseStore(StorePath);
        using var process = Process.GetCurrentProcess();
        var now = DateTimeOffset.UtcNow;
        Seed(new DashboardOwnerLease(
            Ulid.NewUlid().ToString(), 4317, process.Id,
            process.StartTime.ToUniversalTime().Ticks, now, now, 30));
        var logger = new LevelCapturingLogger();
        using var cts = new CancellationTokenSource();
        var method = typeof(HttpLoop).GetMethod(
            "WaitForLeaseCoreAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        var wait = (Task)method.Invoke(
            null,
            [4317, TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(1), logger, store, cts.Token])!;

        await Task.Delay(300);
        cts.Cancel();
        await wait.WaitAsync(TimeSpan.FromSeconds(5));

        var stillWaiting = logger.Entries.Where(e => e.Message.StartsWith("Still waiting", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(stillWaiting);
        Assert.All(stillWaiting, e => Assert.Equal(LogLevel.Information, e.Level));
    }

    [Fact]
    public async Task Heartbeat_TransientFailureInsideTtl_KeepsOwnerMode()
    {
        var failNext = 0;
        var successfulWrites = 0;
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            writeFile: (path, content) =>
            {
                // Three failures exhaust the store's own retry, so HeartbeatAsync throws once.
                if (Interlocked.Decrement(ref failNext) >= 0) throw new IOException("the file is in use");
                File.WriteAllText(path, content);
                Interlocked.Increment(ref successfulWrites);
            });
        using var process = Process.GetCurrentProcess();
        var ticks = process.StartTime.ToUniversalTime().Ticks;
        var lease = (await store.TryAcquireAsync(4317, process.Id, ticks))!;
        var writesAfterAcquire = successfulWrites;
        Interlocked.Exchange(ref failNext, 3);

        var logger = new LevelCapturingLogger();
        using var ownerCts = new CancellationTokenSource();
        var heartbeat = InvokeHeartbeat(store, lease, ownerCts, TimeSpan.FromMilliseconds(20), logger);

        await Task.Delay(400);
        var cancelled = ownerCts.IsCancellationRequested;
        ownerCts.Cancel();
        await heartbeat.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(cancelled, "A transient heartbeat failure inside the TTL must not stop owner mode.");
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("stopping owner mode", StringComparison.Ordinal));
        Assert.True(successfulWrites > writesAfterAcquire, "The heartbeat should renew again after the transient failure.");
    }

    [Fact]
    public async Task Heartbeat_FailureWithNoTtlBudgetLeft_StopsOwnerModeWithWarning()
    {
        var store = new DashboardOwnerLeaseStore(StorePath);
        using var process = Process.GetCurrentProcess();
        var ticks = process.StartTime.ToUniversalTime().Ticks;
        var acquired = (await store.TryAcquireAsync(4317, process.Id, ticks))!;
        var failingStore = new DashboardOwnerLeaseStore(
            StorePath,
            writeFile: (_, _) => throw new UnauthorizedAccessException("access denied"));
        // A zero TTL leaves no budget, so the first failure must stop owner mode.
        var lease = acquired with { TtlSeconds = 0 };

        var logger = new LevelCapturingLogger();
        using var ownerCts = new CancellationTokenSource();
        var heartbeat = InvokeHeartbeat(failingStore, lease, ownerCts, TimeSpan.FromMilliseconds(20), logger);
        await heartbeat.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(ownerCts.IsCancellationRequested);
        Assert.Contains(logger.Entries, e =>
            e.Level == LogLevel.Warning && e.Message.Contains("stopping owner mode", StringComparison.Ordinal));
    }

    private static Task InvokeHeartbeat(
        DashboardOwnerLeaseStore store,
        DashboardOwnerLease lease,
        CancellationTokenSource ownerCts,
        TimeSpan interval,
        ILogger logger)
    {
        var method = typeof(HttpLoop).GetMethod(
            "RunHeartbeatAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        return (Task)method.Invoke(null, [store, lease, ownerCts, interval, logger])!;
    }

    [Fact]
    public async Task ExpiredLease_LiveOwner_LogsWarningAndKeepsLease()
    {
        var logger = new CapturingLogger();
        var store = new DashboardOwnerLeaseStore(StorePath, _clock, logger: logger);
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        var seeded = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            process.Id,
            process.StartTime.ToUniversalTime().Ticks,
            now.AddSeconds(-31),
            now.AddSeconds(-31),
            30);
        Seed(seeded);

        Assert.Null(await store.TryAcquireAsync(4317, 222, 2000));
        Assert.Contains(logger.Messages, m => m.Contains("expired heartbeat", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExpiredLease_LiveOwner_LogsTheWarningOnlyOnce()
    {
        var logger = new CapturingLogger();
        var store = new DashboardOwnerLeaseStore(StorePath, _clock, logger: logger);
        using var process = Process.GetCurrentProcess();
        var now = _clock.GetUtcNow();
        var seeded = new DashboardOwnerLease(
            Ulid.NewUlid().ToString(),
            4317,
            process.Id,
            process.StartTime.ToUniversalTime().Ticks,
            now.AddSeconds(-31),
            now.AddSeconds(-31),
            30);
        Seed(seeded);

        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Null(await store.TryAcquireAsync(4317, 222, 2000));
        }

        Assert.Single(logger.Messages, m => m.Contains("expired heartbeat", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HeartbeatAsync_AcceptedDuringGrace_ResetsExpiryAndReleasesWithoutWaitingForHardGrace()
    {
        var store = NewStore();
        var lease = (await store.TryAcquireAsync(4317, 111, 1000))!;
        _clock.Advance(TimeSpan.FromSeconds(60)); // past TTL, inside 120 s hard grace

        // A late heartbeat proves the owner is alive and resumes normal liveness.
        Assert.True(await store.HeartbeatAsync(lease.LeaseId, 111, 1000));

        _clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(await store.ReadAsync(4317));
    }

    [Fact]
    public async Task ReadAsync_AccessDeniedOnRead_Propagates()
    {
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            readFile: _ => throw new UnauthorizedAccessException("file is in use"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.ReadAsync(4317));
    }

    [Fact]
    public async Task TryAcquire_TransientWriteFailure_RetriesThenSucceeds()
    {
        var failures = 2;
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            writeFile: (path, content) =>
            {
                if (failures-- > 0) throw new IOException("the file is in use");
                File.WriteAllText(path, content);
            });

        var acquired = await store.TryAcquireAsync(4317, 222, 2000);

        Assert.NotNull(acquired);
        Assert.Equal(222, (await store.ReadAsync(4317))!.ProcessId);
    }

    [Fact]
    public async Task TryAcquire_PersistentWriteFailure_Propagates()
    {
        var store = new DashboardOwnerLeaseStore(
            StorePath,
            writeFile: (_, _) => throw new UnauthorizedAccessException("access denied"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.TryAcquireAsync(4317, 222, 2000));
        Assert.Null(await new DashboardOwnerLeaseStore(StorePath).ReadAsync(4317));
    }

    private sealed class LevelCapturingLogger : ILogger
    {
        private readonly object _gate = new();
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get { lock (_gate) return _entries.ToList(); }
        }

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_gate) _entries.Add((logLevel, formatter(state, exception)));
        }

        private sealed class NullScope : IDisposable
        {
            public static readonly NullScope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class CapturingLogger : ILogger<DashboardOwnerLeaseStore>
    {
        public List<string> Messages { get; } = [];

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => Scope.Instance;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));

        private sealed class Scope : IDisposable
        {
            public static readonly Scope Instance = new();
            public void Dispose() { }
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
