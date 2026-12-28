// Runs Eling Desktop for development and restarts it only after a build succeeds:
//   dotnet run scripts/DevDesktop.cs
// `dotnet watch` stops the app before it builds, so a half-written change leaves
// no window. Here the running app stays up until the next build is ready.
// The script's own apphost stays out of the repo's .bin, as for DevRelay.cs.
#:property OutputPath=$(BaseOutputPath)

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

var repoRoot = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ScriptPath())!, ".."));
var project = Path.Combine(repoRoot, "src", "desktop", "Eling.Desktop", "Eling.Desktop.csproj");
var binaryName = OperatingSystem.IsWindows() ? "eling-desktop.exe" : "eling-desktop";
// Two output folders in turn, so a build never writes under the running app.
string[] slots = [".bin-dev-desktop-a", ".bin-dev-desktop-b"];
var nextSlot = 0;
Process? app = null;

var changes = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
string[] sourceFolders = [Path.Combine(repoRoot, "src", "desktop"), Path.Combine(repoRoot, "src", "backend", "Eling.Core")];
var watchers = sourceFolders.Select(Watch).ToList();

AppDomain.CurrentDomain.ProcessExit += (_, _) => Stop();
Console.CancelKeyPress += (_, _) => Stop();

changes.Writer.TryWrite(true);
while (await changes.Reader.WaitToReadAsync())
{
    // Let a burst of saves finish: build once no change arrived for a second.
    do
    {
        while (changes.Reader.TryRead(out _)) { }
        await Task.Delay(TimeSpan.FromSeconds(1));
    }
    while (changes.Reader.TryPeek(out _));

    var slot = slots[nextSlot];
    Log($"Building into {slot}...");
    if (await BuildAsync(slot))
    {
        Stop();
        Start(slot);
        nextSlot = 1 - nextSlot;
    }
    else if (app is { HasExited: false })
    {
        Log("Build failed. The running app stays as it is.");
    }
    else
    {
        Log("Build failed and no app is running. Waiting for the next change.");
    }
}

GC.KeepAlive(watchers);

FileSystemWatcher Watch(string folder)
{
    var watcher = new FileSystemWatcher(folder) { IncludeSubdirectories = true, InternalBufferSize = 64 * 1024 };
    watcher.Changed += OnSourceChanged;
    watcher.Created += OnSourceChanged;
    watcher.Deleted += OnSourceChanged;
    watcher.Renamed += OnSourceChanged;
    watcher.Error += (_, e) =>
    {
        Log($"Watching {folder} lost events ({e.GetException().Message}); building to be safe.");
        changes.Writer.TryWrite(true);
    };
    watcher.EnableRaisingEvents = true;
    return watcher;
}

void OnSourceChanged(object sender, FileSystemEventArgs e)
{
    var path = e.FullPath;
    var separator = Path.DirectorySeparatorChar;
    if (path.Contains($"{separator}obj{separator}") || path.Contains($"{separator}bin{separator}")) return;
    if (Path.GetExtension(path) is ".cs" or ".axaml" or ".csproj" or ".png" or ".ico")
    {
        changes.Writer.TryWrite(true);
    }
}

async Task<bool> BuildAsync(string slot)
{
    var start = new ProcessStartInfo("dotnet")
    {
        WorkingDirectory = repoRoot,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
    };
    foreach (var argument in new[] { "build", project, "--nologo", "-v", "q" })
    {
        start.ArgumentList.Add(argument);
    }

    start.Environment["ELING_OUTPUT_ROOT"] = slot;

    using var build = Process.Start(start)!;
    var output = build.StandardOutput.ReadToEndAsync();
    var errors = build.StandardError.ReadToEndAsync();
    await build.WaitForExitAsync();
    if (build.ExitCode == 0) return true;

    var lines = (await output + await errors).Split('\n').Where(line => line.Contains("error ")).Distinct().ToList();
    foreach (var line in lines.Count > 0 ? lines : [$"dotnet build exited with {build.ExitCode}"])
    {
        Console.WriteLine(line.TrimEnd());
    }

    return false;
}

void Start(string slot)
{
    var binary = Path.Combine(repoRoot, slot, binaryName);
    var start = new ProcessStartInfo(binary) { WorkingDirectory = repoRoot };
    start.Environment.Remove("ELING_OUTPUT_ROOT");
    app = Process.Start(start);
    Log($"Started {slot}/{binaryName} (pid {app?.Id}).");
}

void Stop()
{
    try
    {
        if (app is { HasExited: false })
        {
            app.Kill(entireProcessTree: true);
            app.WaitForExit(5000);
        }
    }
    catch (InvalidOperationException ex)
    {
        Log($"The app had already stopped: {ex.Message}");
    }
}

static void Log(string message) => Console.WriteLine($"[DevDesktop {DateTime.Now:HH:mm:ss}] {message}");

static string ScriptPath([CallerFilePath] string path = "") => path;
