#:include lib/DevSlotSelection.cs
#:include lib/McpSubscription.cs
#:include lib/McpClientSession.cs
#:include lib/DevRetryBackoff.cs
#:include lib/DevSlotMarkers.cs
#:include lib/DevRelayLeaderLock.cs
#:include lib/DevBackendHealth.cs
// The relay's own apphost goes under .bin-relay, never the repo's .bin. Directory.Build.props
// points OutputPath at .bin for every project, and .bin is where dev builds and publishes put
// libhostfxr/libhostpolicy: an apphost found there fails with "You must install or update .NET".
#:property OutputPath=$(BaseOutputPath)

using DevRelay;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

// Enforce UTF-8 without BOM on console streams
Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);

var repoRoot = ResolveRepoRoot();
var backendCsproj = Path.Combine(repoRoot, "src", "backend", "Eling.Backend", "Eling.Backend.csproj");
var slotA = Path.Combine(repoRoot, ".bin-dev-a");
var slotB = Path.Combine(repoRoot, ".bin-dev-b");
var logPath = Path.Combine(repoRoot, ".bin-dev-relay.log");
var leaderPath = Path.Combine(repoRoot, ".bin-dev-relay.leader");
var unhealthyGrace = TimeSpan.FromSeconds(45);
var startupGrace = TimeSpan.FromSeconds(120);

string currentSlot = "a";
string currentSlotDir = slotA;
string lastGoodSlot = "a";
Process? currentChild = null;
StreamWriter? activeChildIn = null;
bool isRestarting = false;
var session = new McpClientSession();

// Build and health state. stateLock guards the fields the file watcher also writes.
var stateLock = new object();
bool sourceDirty = false;
bool deferLogged = false;
DateTime nextBuildUtc = DateTime.UtcNow;
int buildFailures = 0;
string lastFailureSummary = "";
DevRelayLeaderLock? leader = null;
DateTime childStartedUtc = DateTime.UtcNow;
DateTime healthGraceUntilUtc = DateTime.MinValue;
DateTime? unhealthySinceUtc = null;
Process? handledDeadChild = null;
DateTime nextRespawnUtc = DateTime.MinValue;
int respawnFailures = 0;

// Every backend generation (and the pnpm/next tree it spawns for 4427) joins this
// job. KILL_ON_JOB_CLOSE makes the OS reap the whole tree when the relay dies for
// any reason, so no orphaned backend/node keeps 4417/4427 bound.
var job = KillOnCloseJob.Create();
var relayLock = new SemaphoreSlim(1, 1);
var pendingQueue = new ConcurrentQueue<string>();
var outbox = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

void Log(string message)
{
    var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
    try
    {
        File.AppendAllText(logPath, line + Environment.NewLine);
    }
    catch (IOException ex)
    {
        Console.Error.WriteLine($"[DevRelay] Log file unavailable: {ex.Message}");
    }

    Console.Error.WriteLine(line);
}

Log($"[DevRelay] Starting. Repo root: {repoRoot}");

// Ensure an initial binary exists, in whichever slot is safe to use. A stale one is
// started as is and rebuilt behind it: MCP clients give up after 30 s, which a
// build plus a backend start can exceed.
var initialSlot = EnsureInitialSlot(slotA, slotB, backendCsproj, repoRoot);

// Graceful cleanup on process exit
AppDomain.CurrentDomain.ProcessExit += (_, _) =>
{
    try
    {
        if (currentChild != null && !currentChild.HasExited)
        {
            currentChild.Kill(entireProcessTree: true);
        }
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[DevRelay] Could not stop the backend on exit: {ex.Message}");
    }
};

// 1. Start outbox consumer (writes to OpenCode stdout)
_ = Task.Run(async () =>
{
    var clientOut = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    await foreach (var line in outbox.Reader.ReadAllAsync())
    {
        await clientOut.WriteLineAsync(line);
    }
});

// 2. Start initial child backend
await StartChildAsync(initialSlot, DirOf(initialSlot), isReplay: false);
lastGoodSlot = initialSlot;
sourceDirty = IsStale(DirOf(initialSlot));
nextBuildUtc = DateTime.UtcNow.AddSeconds(5);

// 3. Keep FileSystemWatcher and Timer rooted in top-level variables (prevent GC collection!)
var backendDir = Path.Combine(repoRoot, "src", "backend");
FileSystemWatcher? watcher = null;
Timer? debounceTimer = null;
var timerLock = new object();

if (Directory.Exists(backendDir))
{
    watcher = new FileSystemWatcher(backendDir)
    {
        IncludeSubdirectories = true,
        EnableRaisingEvents = true,
        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size
    };

    void OnChange(object sender, FileSystemEventArgs e)
    {
        var path = e.FullPath;

        // Ignore build artifacts, temp files, obj/bin folders
        if (path.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/obj/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/bin/", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var ext = Path.GetExtension(path);
        if (!string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".csproj", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        lock (timerLock)
        {
            debounceTimer?.Dispose();
            debounceTimer = new Timer(_ => OnSourceChanged(), null, 600, Timeout.Infinite);
        }
    }

    watcher.Changed += OnChange;
    watcher.Created += OnChange;
    watcher.Deleted += OnChange;
    watcher.Renamed += (s, e) => OnChange(s, e);
    Log($"[DevRelay] FileSystemWatcher active on {backendDir}");
}
else
{
    Log($"[DevRelay] WARNING: Backend dir not found: {backendDir}");
}

// The supervisor restarts a dead or unhealthy backend and retries failed builds.
// Only the relay holding the leader lock acts on 4417 and the build slots.
_ = Task.Run(SupervisorLoopAsync);

// 4. Main inbox loop (reads from OpenCode stdin)
var clientIn = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
while (await clientIn.ReadLineAsync() is { } line)
{
    if (string.IsNullOrWhiteSpace(line)) continue;

    await relayLock.WaitAsync();
    try
    {
        // Under the lock: a restart must either replay this line or see it arrive.
        session.OnClientLine(line);
        if (activeChildIn != null && !isRestarting)
        {
            await activeChildIn.WriteLineAsync(line);
            await activeChildIn.FlushAsync();
        }
        else
        {
            pendingQueue.Enqueue(line);
        }
    }
    finally
    {
        relayLock.Release();
    }
}

// Client disconnected: clean up child
try
{
    if (currentChild != null && !currentChild.HasExited)
    {
        currentChild.Kill(entireProcessTree: true);
    }
}
catch (Exception ex)
{
    Log($"[DevRelay] Could not stop the backend on disconnect: {ex.Message}");
}

Log("[DevRelay] OpenCode disconnected. Shutting down.");
return 0;

// ============================================================================
// Helper Methods
// ============================================================================

string DirOf(string slot) => slot == "a" ? slotA : slotB;

string OtherSlot(string slot) => slot == "a" ? "b" : "a";

// Runs for every relay: each one respawns its own dead backend. Only the leader
// builds and restarts the backend that serves 4417.
async Task SupervisorLoopAsync()
{
    using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
    while (await timer.WaitForNextTickAsync())
    {
        try
        {
            await SupervisorTickAsync();
        }
        catch (Exception ex)
        {
            Log($"[DevRelay] Supervisor step failed; retrying in 2 s: {ex.Message}");
        }
    }
}

async Task SupervisorTickAsync()
{
    await RespawnOwnChildAsync();

    if (leader == null)
    {
        leader = DevRelayLeaderLock.TryAcquire(leaderPath);
        if (leader == null) return;

        // A live child already runs from the good slot; otherwise the newest build wins.
        lock (stateLock)
        {
            lastGoodSlot = currentChild is { HasExited: false }
                ? currentSlot
                : (BuiltUtc(slotA) >= BuiltUtc(slotB) ? "a" : "b");
            sourceDirty |= IsStale(DirOf(lastGoodSlot));
            nextBuildUtc = DateTime.UtcNow;
        }
        Log("[DevRelay] This relay is now the leader: it supervises 4417 and builds.");
    }

    await BuildIfDueAsync();
    await SuperviseBackendAsync();
}

// A dead child is respawned from the last slot whose build succeeded. Repeated
// quick deaths back off; a child that lived a minute resets the count.
async Task RespawnOwnChildAsync()
{
    var child = currentChild;
    if (child is not { HasExited: true }) return;

    if (!ReferenceEquals(child, handledDeadChild))
    {
        handledDeadChild = child;
        var lived = DateTime.UtcNow - childStartedUtc;
        respawnFailures = lived > TimeSpan.FromMinutes(1) ? 1 : respawnFailures + 1;
        var delay = DevRetryBackoff.Delay(respawnFailures - 1);
        nextRespawnUtc = DateTime.UtcNow + delay;
        Log($"[DevRelay] Backend PID {child.Id} on slot {currentSlot.ToUpper()} exited (code {child.ExitCode}); respawning in {delay.TotalSeconds:0} s.");
    }

    if (DateTime.UtcNow < nextRespawnUtc) return;

    var slot = RunnableSlot();
    if (slot == null) return;
    await RestartChildAsync(slot, DirOf(slot));
}

// The last successful slot, or the other one when only it has a binary.
string? RunnableSlot()
{
    foreach (var slot in new[] { lastGoodSlot, OtherSlot(lastGoodSlot) })
    {
        if (HasBinary(DirOf(slot))) return slot;
    }

    return null;
}

void OnSourceChanged()
{
    lock (stateLock)
    {
        sourceDirty = true;
        nextBuildUtc = DateTime.UtcNow;
    }
}

bool IsStale(string slotDir) => !HasBinary(slotDir) || NewestSourceUtc(repoRoot) > BuiltUtc(slotDir);

async Task BuildIfDueAsync()
{
    bool due;
    lock (stateLock) due = sourceDirty && DateTime.UtcNow >= nextBuildUtc;
    if (!due) return;

    // Never build into the slot the last good binary lives in, nor into a slot a
    // peer backend is running from (that copy would be locked or overwrite a live dll).
    var target = OtherSlot(lastGoodSlot);
    var targetDir = DirOf(target);
    if (IsSlotInUse(targetDir))
    {
        lock (stateLock) nextBuildUtc = DateTime.UtcNow.AddSeconds(10);
        if (!deferLogged) Log($"[DevRelay] Slot {target.ToUpper()} is serving another backend; the build waits until it is free.");
        deferLogged = true;
        return;
    }

    deferLogged = false;
    lock (stateLock) sourceDirty = false;
    if (buildFailures == 0) Log($"[DevRelay] Compiling into slot {target.ToUpper()}...");
    var startedUtc = DateTime.UtcNow;

    string? errorText;
    try
    {
        errorText = await RunBuildAsync(targetDir);
    }
    catch (Exception ex)
    {
        errorText = ex.Message;
    }

    if (errorText != null)
    {
        int failures;
        lock (stateLock)
        {
            sourceDirty = true;
            failures = ++buildFailures;
            nextBuildUtc = DateTime.UtcNow + DevRetryBackoff.Delay(failures);
        }
        ReportBuildFailure(target, errorText, failures);
        return;
    }

    MarkBuilt(targetDir, startedUtc);
    lock (stateLock)
    {
        buildFailures = 0;
        lastGoodSlot = target;
    }
    Log($"[DevRelay] Build SUCCEEDED. Auto-applying changes to slot {target.ToUpper()}...");

    // Replacing a backend that has not answered the client yet would restart the
    // client's connect timeout. An idle client never answers, so the wait is bounded.
    if (currentChild is { HasExited: false } starting)
    {
        await Task.WhenAny(session.Connected, starting.WaitForExitAsync(), Task.Delay(TimeSpan.FromSeconds(20)));
    }
    await RestartChildAsync(target, targetDir);
}

void ReportBuildFailure(string target, string errorText, int failures)
{
    var summary = SummarizeBuildErrors(errorText);
    var delay = DevRetryBackoff.Delay(failures);
    var serving = lastGoodSlot.ToUpper();
    if (failures == 1 || summary != lastFailureSummary)
    {
        Log($"[DevRelay] Build FAILED into slot {target.ToUpper()} (attempt {failures}): {summary}. Slot {serving} keeps serving; retry in {delay.TotalSeconds:0} s.");
        foreach (var line in errorText.Split('\n').Where(l => l.Trim().Length > 0).Take(40))
        {
            Log($"[DevRelay Build] {line.Trim()}");
        }
    }
    else if (DevRetryBackoff.ShouldLog(failures))
    {
        Log($"[DevRelay] Build still failing (attempt {failures}, same error); retry in {delay.TotalSeconds:0} s.");
    }

    lastFailureSummary = summary;
}

string SummarizeBuildErrors(string text)
{
    foreach (var raw in text.Split('\n'))
    {
        var line = raw.Trim();
        if (line.Contains(": error ", StringComparison.Ordinal)) return line;
    }

    return "build exited without an error line";
}

// Returns null on success, otherwise the build's output.
async Task<string?> RunBuildAsync(string targetDir)
{
    var psi = new ProcessStartInfo
    {
        FileName = "dotnet",
        WorkingDirectory = repoRoot,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false
    };

    psi.ArgumentList.Add("build");
    psi.ArgumentList.Add(backendCsproj);
    psi.ArgumentList.Add("-c");
    psi.ArgumentList.Add("Debug");
    psi.ArgumentList.Add("-o");
    psi.ArgumentList.Add(targetDir);
    psi.ArgumentList.Add("-v");
    psi.ArgumentList.Add("q");
    psi.ArgumentList.Add("--nologo");

    using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet build.");

    // Read stdout and stderr concurrently to prevent pipe buffer deadlocks!
    var outTask = proc.StandardOutput.ReadToEndAsync();
    var errTask = proc.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
    var timedOut = false;
    try
    {
        await proc.WaitForExitAsync(timeout.Token);
    }
    catch (OperationCanceledException)
    {
        // A hung build would stall the supervisor, so it is killed and retried.
        timedOut = true;
        proc.Kill(entireProcessTree: true);
    }

    var outText = await outTask;
    var errText = await errTask;
    if (timedOut) return "dotnet build did not finish within 10 minutes; it was killed.";
    if (proc.ExitCode == 0) return null;
    return $"{errText}\n{outText}";
}

// Replaces a backend that is alive but not answering 4417 once the grace has passed.
// A healthy backend of any relay counts; this relay only ever restarts its own child.
async Task SuperviseBackendAsync()
{
    var now = DateTime.UtcNow;
    if (await DevBackendHealth.IsHealthyAsync(4417, CancellationToken.None))
    {
        unhealthySinceUtc = null;
        return;
    }

    unhealthySinceUtc ??= now;
    if (now < healthGraceUntilUtc || now - unhealthySinceUtc.Value < unhealthyGrace) return;

    var slot = RunnableSlot();
    if (slot == null) return;

    Log($"[DevRelay] Port 4417 has no healthy backend for {(now - unhealthySinceUtc.Value).TotalSeconds:0} s; restarting this relay's backend on slot {slot.ToUpper()}.");
    unhealthySinceUtc = null;
    await RestartChildAsync(slot, DirOf(slot));
}

async Task StartChildAsync(string slot, string slotDir, bool isReplay)
{
    await relayLock.WaitAsync();
    try
    {
        var child = SpawnChild(slot, slotDir);
        Log($"[DevRelay] Spawned backend on slot {slot.ToUpper()} (PID {child.Id})");
        AttachChildPipes(child, isReplay);

        if (isReplay && session.InitializeLine is { } initialize)
        {
            await activeChildIn!.WriteLineAsync(initialize);
            await activeChildIn.FlushAsync();
        }
    }
    finally
    {
        relayLock.Release();
    }
}

// Caller holds relayLock.
Process SpawnChild(string slot, string slotDir)
{
    var child = Process.Start(CreateChildPsi(slotDir, repoRoot))
        ?? throw new InvalidOperationException("Failed to spawn backend process.");
    currentSlot = slot;
    currentSlotDir = slotDir;
    currentChild = child;
    childStartedUtc = DateTime.UtcNow;
    healthGraceUntilUtc = childStartedUtc + startupGrace;
    activeChildIn = new StreamWriter(child.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
    job?.Assign(child);
    DevSlotMarkers.Mark(slotDir, child.Id);
    return child;
}

async Task RestartChildAsync(string nextSlot, string nextDir)
{
    await relayLock.WaitAsync();
    isRestarting = true;
    try
    {
        var previous = currentChild;
        var killedLive = previous is { HasExited: false };
        if (previous != null)
        {
            DevSlotMarkers.Unmark(currentSlotDir, previous.Id);
        }

        if (previous != null && killedLive)
        {
            try
            {
                // Only the backend process: the dashboard dev server runs as a
                // shell job under it and must outlive the restart.
                previous.Kill();
                await previous.WaitForExitAsync();
            }
            catch (InvalidOperationException ex)
            {
                Log($"[DevRelay] Backend PID {previous.Id} was already gone: {ex.Message}");
            }

            // The old backend may still hold 4417; 4427 stays bound on purpose.
            await WaitPortFreeAsync(4417, TimeSpan.FromSeconds(15));
        }

        var child = SpawnChild(nextSlot, nextDir);
        Log($"[DevRelay] Restarted backend on slot {nextSlot.ToUpper()} (PID {child.Id})");
        var input = activeChildIn!;

        if (session.InitializeLine is { } initialize)
        {
            AttachChildPipes(child, isReplay: session.InitializeAnswered);
            await input.WriteLineAsync(initialize);
            await input.FlushAsync();
        }
        else
        {
            // No handshake to replay (MCP 2026-07-28), but the subscriptions died
            // with the old backend.
            AttachChildPipes(child, isReplay: false);
            var subscriptions = session.ReopenSubscriptions();
            foreach (var subscription in subscriptions)
            {
                await input.WriteLineAsync(subscription);
            }
            await input.FlushAsync();
            Log($"[DevRelay] Client uses no initialize handshake; reopened {subscriptions.Count} subscription(s).");
        }
    }
    finally
    {
        isRestarting = false;
        relayLock.Release();
    }
}

void AttachChildPipes(Process child, bool isReplay)
{
    var generation = session.BeginBackend();

    // Stderr forwarding
    _ = Task.Run(async () =>
    {
        try
        {
            var errReader = child.StandardError;
            while (await errReader.ReadLineAsync() is { } errLine)
            {
                await Console.Error.WriteLineAsync(errLine);
            }
        }
        catch (Exception ex)
        {
            Log($"[DevRelay] Backend stderr closed: {ex.Message}");
        }
    });

    // Stdout forwarding
    _ = Task.Run(async () =>
    {
        try
        {
            var outReader = child.StandardOutput;
            var needsReplayHandling = isReplay;

            while (await outReader.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                if (needsReplayHandling)
                {
                    needsReplayHandling = false;
                    Log("[DevRelay] Received initialize response from new child. Swallowing and sending initialized notification.");

                    await relayLock.WaitAsync();
                    try
                    {
                        if (activeChildIn != null)
                        {
                            await activeChildIn.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                            await activeChildIn.FlushAsync();

                            while (pendingQueue.TryDequeue(out var pending))
                            {
                                await activeChildIn.WriteLineAsync(pending);
                            }
                            await activeChildIn.FlushAsync();
                        }
                    }
                    finally
                    {
                        relayLock.Release();
                    }

                    // Tell OpenCode tools may have changed
                    outbox.Writer.TryWrite("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}");
                    Log("[DevRelay] Emitted notifications/tools/list_changed to OpenCode.");
                    continue;
                }

                if (session.OnBackendLine(line, generation) is { } reply) outbox.Writer.TryWrite(reply);
            }
        }
        catch (Exception ex)
        {
            Log($"[DevRelay] Backend stdout closed: {ex.Message}");
        }
    });
}

ProcessStartInfo CreateChildPsi(string slotDir, string root)
{
    var exePath = Path.Combine(slotDir, "eling-backend.exe");
    var dllPath = Path.Combine(slotDir, "eling-backend.dll");

    var psi = new ProcessStartInfo();
    if (File.Exists(exePath))
    {
        psi.FileName = exePath;
    }
    else
    {
        psi.FileName = "dotnet";
        psi.ArgumentList.Add("exec");
        psi.ArgumentList.Add(dllPath);
    }

    psi.WorkingDirectory = root;
    psi.RedirectStandardInput = true;
    psi.RedirectStandardOutput = true;
    psi.RedirectStandardError = true;
    psi.UseShellExecute = false;

    var port = Environment.GetEnvironmentVariable("ELING_DASHBOARD_PORT") ?? "4417";
    psi.EnvironmentVariables["ELING_DASHBOARD_PORT"] = port;
    psi.EnvironmentVariables["ELING_OUTPUT_ROOT"] = Path.GetFileName(slotDir);
    psi.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"] = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
    psi.EnvironmentVariables["ELING_WATCH_DASHBOARD"] = Environment.GetEnvironmentVariable("ELING_WATCH_DASHBOARD") ?? "1";

    return psi;
}

bool IsSlotInUse(string slotDir)
{
    // Markers cover Linux, where an open of a mapped dll is not blocked. The
    // exclusive open below covers Windows, where it is.
    if (DevSlotMarkers.IsServing(slotDir)) return true;

    foreach (var name in new[] { "eling-backend.exe", "eling-backend.dll" })
    {
        var path = Path.Combine(slotDir, name);
        if (!File.Exists(path)) continue;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    return false;
}

string EnsureInitialSlot(string dirA, string dirB, string csproj, string root)
{
    var aInUse = IsSlotInUse(dirA);
    var bInUse = IsSlotInUse(dirB);
    var slot = DevSlotSelection.ChooseInitialSlot(aInUse, bInUse);
    var targetSlot = slot == DevSlotSelection.SlotA ? dirA : dirB;

    if (aInUse || bInUse)
    {
        Log($"[DevRelay] Slot in use detected (A={aInUse}, B={bInUse}); using slot {slot.ToUpper()}.");
    }

    if (!DevSlotSelection.ShouldBuildInitialSlot(aInUse, bInUse))
    {
        Log("[DevRelay] Both slots are in use; reusing slot A without building.");
        return slot;
    }

    var newestSource = NewestSourceUtc(root);
    if (HasBinary(targetSlot))
    {
        if (BuiltUtc(targetSlot) >= newestSource) return slot;

        var otherSlot = slot == DevSlotSelection.SlotA ? DevSlotSelection.SlotB : DevSlotSelection.SlotA;
        var otherDir = slot == DevSlotSelection.SlotA ? dirB : dirA;
        var otherInUse = slot == DevSlotSelection.SlotA ? bInUse : aInUse;
        if (!otherInUse && HasBinary(otherDir) && BuiltUtc(otherDir) >= newestSource)
        {
            Log($"[DevRelay] Slot {slot.ToUpper()} is stale; slot {otherSlot.ToUpper()} is current, using that.");
            return otherSlot;
        }

        Log($"[DevRelay] Slot {slot.ToUpper()} is stale; starting it now and rebuilding in the background.");
        return slot;
    }

    Log($"[DevRelay] Performing initial build into slot {slot.ToUpper()}...");
    var buildStartedUtc = DateTime.UtcNow;
    var psi = new ProcessStartInfo
    {
        FileName = "dotnet",
        WorkingDirectory = root,
        UseShellExecute = false
    };
    psi.ArgumentList.Add("build");
    psi.ArgumentList.Add(csproj);
    psi.ArgumentList.Add("-c");
    psi.ArgumentList.Add("Debug");
    psi.ArgumentList.Add("-o");
    psi.ArgumentList.Add(targetSlot);
    using var p = Process.Start(psi)!;
    p.WaitForExit();
    if (p.ExitCode == 0)
    {
        MarkBuilt(targetSlot, buildStartedUtc);
        return slot;
    }

    Log($"[DevRelay] Initial slot build failed (exit code {p.ExitCode}).");
    // Nothing usable was produced in the chosen slot: fall back to A, whose
    // binary (if any) is the only one left.
    Log("[DevRelay] Falling back to slot A after the failed initial build.");
    return DevSlotSelection.SlotA;
}

bool HasBinary(string slotDir) =>
    File.Exists(Path.Combine(slotDir, "eling-backend.exe")) || File.Exists(Path.Combine(slotDir, "eling-backend.dll"));

// The stamp holds the build's start time. File times of the output do not work:
// an incremental build leaves eling-backend.dll untouched when only another
// project changed, and the slot would look stale forever.
string StampPath(string slotDir) => Path.Combine(slotDir, ".devrelay-built");

void MarkBuilt(string slotDir, DateTime startedUtc)
{
    try
    {
        File.WriteAllText(StampPath(slotDir), "");
        File.SetLastWriteTimeUtc(StampPath(slotDir), startedUtc);
    }
    catch (Exception ex) { Log($"[DevRelay] Could not stamp the slot: {ex.Message}"); }
}

DateTime BuiltUtc(string slotDir) =>
    File.Exists(StampPath(slotDir)) ? File.GetLastWriteTimeUtc(StampPath(slotDir)) : DateTime.MinValue;

DateTime NewestSourceUtc(string root)
{
    var newest = DateTime.MinValue;
    var dir = Path.Combine(root, "src", "backend");
    if (!Directory.Exists(dir)) return newest;
    try
    {
        foreach (var file in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
        {
            if (!(file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))) continue;
            var path = file.Replace('\\', '/');
            if (path.Contains("/obj/", StringComparison.OrdinalIgnoreCase) || path.Contains("/bin/", StringComparison.OrdinalIgnoreCase)) continue;
            var time = File.GetLastWriteTimeUtc(file);
            if (time > newest) newest = time;
        }
    }
    catch (Exception ex) { Log($"[DevRelay] Source scan stopped early: {ex.Message}"); }
    return newest;
}

async Task WaitPortFreeAsync(int port, TimeSpan timeout)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            await client.ConnectAsync("127.0.0.1", port, cts.Token);
        }
        catch
        {
            return; // refused or timed out: nothing is serving the port
        }

        await Task.Delay(500);
    }

    Log($"[DevRelay] WARNING: port {port} still bound after {timeout.TotalSeconds:0}s; spawning anyway.");
}

string ResolveRepoRoot()
{
    var dir = Directory.GetCurrentDirectory();
    while (!string.IsNullOrEmpty(dir))
    {
        if (File.Exists(Path.Combine(dir, "Eling.slnx")) || Directory.Exists(Path.Combine(dir, "src", "backend")))
        {
            return dir;
        }
        var parent = Directory.GetParent(dir);
        if (parent == null) break;
        dir = parent.FullName;
    }
    return Directory.GetCurrentDirectory();
}

/// <summary>
/// Windows Job Object with KILL_ON_JOB_CLOSE and BREAKAWAY_OK. Processes assigned
/// to it (and their descendants) are terminated by the OS when the relay exits,
/// even if the relay is killed without running its ProcessExit handler - except a
/// child that explicitly asks to break away (a detached shell job), which needs
/// BREAKAWAY_OK or the creation is refused with ERROR_ACCESS_DENIED (5).
/// </summary>
sealed class KillOnCloseJob
{
    private const int ExtendedLimitInformationClass = 9;
    private const uint KillOnJobCloseFlag = 0x2000;
    private const uint BreakawayOkFlag = 0x0800;

    private readonly IntPtr _handle;

    private KillOnCloseJob(IntPtr handle) => _handle = handle;

    public static KillOnCloseJob? Create()
    {
        if (!OperatingSystem.IsWindows()) return null;

        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero) return null;

        var info = new ExtendedLimitInformation();
        info.Basic.LimitFlags = KillOnJobCloseFlag | BreakawayOkFlag;

        var size = Marshal.SizeOf<ExtendedLimitInformation>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, ptr, false);
            if (!SetInformationJobObject(handle, ExtendedLimitInformationClass, ptr, (uint)size)) return null;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return new KillOnCloseJob(handle);
    }

    public void Assign(Process process)
    {
        try { AssignProcessToJobObject(_handle, process.Handle); }
        catch (Exception ex) { Console.Error.WriteLine($"[DevRelay] Job assign failed: {ex.Message}"); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }
}
