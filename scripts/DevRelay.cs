#:include lib/DevSlotSelection.cs

using DevRelay;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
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

string currentSlot = "a";
Process? currentChild = null;
StreamWriter? activeChildIn = null;
string? cachedInitialize = null;
bool isRestarting = false;
bool isBuilding = false;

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
    try { File.AppendAllText(logPath, line + Environment.NewLine); } catch { }
    Console.Error.WriteLine(line);
}

Log($"[DevRelay] Starting. Repo root: {repoRoot}");

// Ensure an initial binary exists, in whichever slot is safe to build into.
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
    catch { }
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
await StartChildAsync(initialSlot, initialSlot == "a" ? slotA : slotB, isReplay: false);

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
            debounceTimer = new Timer(_ =>
            {
                _ = TriggerRebuildAsync();
            }, null, 600, Timeout.Infinite);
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

// 4. Main inbox loop (reads from OpenCode stdin)
var clientIn = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
while (await clientIn.ReadLineAsync() is { } line)
{
    if (string.IsNullOrWhiteSpace(line)) continue;

    if (cachedInitialize == null && line.Contains("\"method\"") && line.Contains("\"initialize\""))
    {
        cachedInitialize = line;
        Log("[DevRelay] Captured MCP initialize handshake from client.");
    }

    await relayLock.WaitAsync();
    try
    {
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
catch { }

Log("[DevRelay] OpenCode disconnected. Shutting down.");
return 0;

// ============================================================================
// Helper Methods
// ============================================================================

async Task TriggerRebuildAsync()
{
    if (isBuilding)
    {
        Log("[DevRelay] Build already in progress, skipping duplicate trigger.");
        return;
    }

    isBuilding = true;
    try
    {
        var nextSlot = (currentSlot == "a") ? "b" : "a";
        var nextDir = (nextSlot == "a") ? slotA : slotB;

        // Never write into a slot whose backend is running: Windows locks the
        // mapped assemblies and the copy fails with MSB3026/MSB3027.
        if (!DevSlotSelection.CanBuildInto(IsSlotInUse(nextDir)))
        {
            Log($"[DevRelay] Slot {nextSlot.ToUpper()} is in use by a running backend; skipping this build instead of hitting a locked copy.");
            return;
        }

        Log($"[DevRelay] File change detected. Compiling into slot {nextSlot.ToUpper()}...");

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
        psi.ArgumentList.Add(nextDir);
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("q");
        psi.ArgumentList.Add("--nologo");

        using var proc = Process.Start(psi);
        if (proc == null) return;

        // Read stdout and stderr concurrently to prevent pipe buffer deadlocks!
        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        await Task.WhenAll(outTask, errTask, proc.WaitForExitAsync());

        var outText = await outTask;
        var errText = await errTask;

        if (proc.ExitCode != 0)
        {
            Log($"[DevRelay] Build FAILED (exit code {proc.ExitCode}). Current backend on slot {currentSlot.ToUpper()} remains active.");
            if (!string.IsNullOrWhiteSpace(errText)) Log($"[DevRelay Build Err] {errText.Trim()}");
            if (!string.IsNullOrWhiteSpace(outText)) Log($"[DevRelay Build Out] {outText.Trim()}");
            return;
        }

        Log($"[DevRelay] Build SUCCEEDED. Auto-applying changes to slot {nextSlot.ToUpper()}...");
        await RestartChildAsync(nextSlot, nextDir);
    }
    catch (Exception ex)
    {
        Log($"[DevRelay] Error during rebuild: {ex.Message}");
    }
    finally
    {
        isBuilding = false;
    }
}

async Task StartChildAsync(string slot, string slotDir, bool isReplay)
{
    await relayLock.WaitAsync();
    try
    {
        currentSlot = slot;
        var psi = CreateChildPsi(slotDir, repoRoot);
        currentChild = Process.Start(psi) ?? throw new InvalidOperationException("Failed to spawn backend process.");
        activeChildIn = new StreamWriter(currentChild.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        job?.Assign(currentChild);

        Log($"[DevRelay] Spawned backend on slot {slot.ToUpper()} (PID {currentChild.Id})");
        AttachChildPipes(currentChild, isReplay);

        if (isReplay && !string.IsNullOrEmpty(cachedInitialize))
        {
            await activeChildIn.WriteLineAsync(cachedInitialize);
            await activeChildIn.FlushAsync();
        }
    }
    finally
    {
        relayLock.Release();
    }
}

async Task RestartChildAsync(string nextSlot, string nextDir)
{
    await relayLock.WaitAsync();
    isRestarting = true;
    try
    {
        if (currentChild != null && !currentChild.HasExited)
        {
            try
            {
                // Only the backend process: the dashboard dev server runs as a
                // shell job under it and must outlive the restart. The job
                // object still reaps everything when the relay itself exits.
                currentChild.Kill();
                await currentChild.WaitForExitAsync();
            }
            catch { }
        }

        // The backend owns 4417; wait for that port, not 4427 - the dashboard
        // job keeps 4427 bound on purpose across the restart.
        await WaitPortFreeAsync(4417, TimeSpan.FromSeconds(15));

        currentSlot = nextSlot;
        var psi = CreateChildPsi(nextDir, repoRoot);
        currentChild = Process.Start(psi) ?? throw new InvalidOperationException("Failed to spawn backend process.");
        activeChildIn = new StreamWriter(currentChild.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
        job?.Assign(currentChild);

        Log($"[DevRelay] Restarted backend on slot {nextSlot.ToUpper()} (PID {currentChild.Id})");

        if (!string.IsNullOrEmpty(cachedInitialize))
        {
            AttachChildPipes(currentChild, isReplay: true);
            await activeChildIn.WriteLineAsync(cachedInitialize);
            await activeChildIn.FlushAsync();
        }
        else
        {
            AttachChildPipes(currentChild, isReplay: false);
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
        catch { }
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

                outbox.Writer.TryWrite(line);
            }
        }
        catch { }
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
    // A running backend keeps its exe and dll mapped, so an exclusive open
    // fails exactly while that slot is live. No process is touched.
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

    var slotExe = Path.Combine(targetSlot, "eling-backend.exe");
    var slotDll = Path.Combine(targetSlot, "eling-backend.dll");
    var hasSlot = File.Exists(slotExe) || File.Exists(slotDll);
    var slotTime = DateTime.MinValue;
    if (File.Exists(slotExe)) slotTime = File.GetLastWriteTimeUtc(slotExe);
    if (File.Exists(slotDll))
    {
        var dllTime = File.GetLastWriteTimeUtc(slotDll);
        if (dllTime > slotTime) slotTime = dllTime;
    }

    var newestSource = DateTime.MinValue;
    var backendDir = Path.Combine(root, "src", "backend");
    if (Directory.Exists(backendDir))
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(backendDir, "*.*", SearchOption.AllDirectories))
            {
                if (!(file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))) continue;
                if (file.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase) || file.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase) ||
                    file.Contains("/obj/", StringComparison.OrdinalIgnoreCase) || file.Contains("/bin/", StringComparison.OrdinalIgnoreCase)) continue;
                var t = File.GetLastWriteTimeUtc(file);
                if (t > newestSource) newestSource = t;
            }
        }
        catch { }
    }

    if (hasSlot && slotTime >= newestSource)
    {
        return slot;
    }

    Log(hasSlot
        ? $"[DevRelay] Slot {slot.ToUpper()} is stale; rebuilding from source..."
        : $"[DevRelay] Performing initial build into slot {slot.ToUpper()}...");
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
        return slot;
    }

    Log($"[DevRelay] Initial slot build failed (exit code {p.ExitCode}).");
    if (hasSlot)
    {
        Log($"[DevRelay] Keeping stale slot {slot.ToUpper()} because the rebuild failed.");
        return slot;
    }

    // Nothing usable was produced in the chosen slot: fall back to A, whose
    // binary (if any) is the only one left.
    Log("[DevRelay] Falling back to slot A after the failed initial build.");
    return DevSlotSelection.SlotA;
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
