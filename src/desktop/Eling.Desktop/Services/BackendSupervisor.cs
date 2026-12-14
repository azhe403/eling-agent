using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

public sealed class BackendSupervisor(ILogger<BackendSupervisor> logger) : ILocalBackend, IDisposable
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(3) };
    private Process? _spawnedProcess;

    public int? ActivePort { get; private set; }
    public string? BaseUrl => ActivePort.HasValue ? $"http://127.0.0.1:{ActivePort.Value}" : null;

    /// <summary>
    /// Probes the given ports in order and returns the first healthy one's base
    /// URL, or null. Never spawns a backend.
    /// </summary>
    public async Task<string?> ProbeAsync(int[] ports, CancellationToken cancellationToken)
    {
        foreach (var port in ports)
        {
            if (await IsHealthyAsync(port, cancellationToken))
            {
                ActivePort = port;
                return $"http://127.0.0.1:{port}";
            }
        }

        return null;
    }

    public async Task<string> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        logger.LogInformation("Ensuring backend is running...");

        // 1. Reuse a backend that is already running (dev port 4417, then staging/default 4317).
        if (await ProbeAsync([4417, 4317], cancellationToken) is not null)
        {
            logger.LogInformation("Found backend on port {Port}", ActivePort);
            return BaseUrl!;
        }

        // 2. Spawn backend process
        logger.LogInformation("No backend found, spawning...");
        await SpawnBackendAsync(cancellationToken);

        // 3. Poll until healthy
        var sw = Stopwatch.StartNew();
        var probe = BackendResilience.ForResult<bool>(
            static healthy => !healthy,
            logger,
            name: "health-probe");

        bool healthy;
        try
        {
            healthy = await probe.ExecuteAsync<bool>(
                async _ => await ProbeAsync([4417], cancellationToken) is not null,
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Backend health probe gave up");
            throw new InvalidOperationException(
                "Backend failed to start or respond to health check within 20 seconds.",
                ex);
        }

        if (healthy)
        {
            logger.LogInformation("Backend started on port {Port} after {Elapsed}s", ActivePort, sw.ElapsedMilliseconds / 1000.0);
            return BaseUrl!;
        }

        throw new InvalidOperationException("Backend failed to start or respond to health check within 20 seconds.");
    }

    /// <summary>Kept for the current shell until it switches to <see cref="ILocalBackend"/>.</summary>
    public Task<string> EnsureBackendRunningAsync(CancellationToken cancellationToken = default)
        => EnsureRunningAsync(cancellationToken);

    private async Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"http://127.0.0.1:{port}/health";
            logger.LogDebug("Probing {Url}", url);
            var response = await HttpClient.GetAsync(url, cancellationToken);
            logger.LogDebug("Port {Port}: {Status}", port, response.StatusCode);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Only the probe's own timeout lands here. A cancellation the caller
            // actually asked for is not a health verdict, and treating it as one
            // made a cancelled EnsureBackendRunningAsync fall through and spawn a
            // backend it had just been told to abandon.
            return false;
        }
        catch (Exception ex)
        {
            logger.LogDebug("Port {Port}: {ErrorType}", port, ex.GetType().Name);
            return false;
        }
    }

    private Task SpawnBackendAsync(CancellationToken cancellationToken)
    {
        var repoRoot = FindRepoRoot();
        logger.LogInformation("Repo root: {RepoRoot}", repoRoot);

        // Try direct exe in base directory (distribution / side-by-side)
        var localExe = Path.Combine(AppContext.BaseDirectory, "eling-backend.exe");
        var binExe = Path.Combine(repoRoot, ".bin", "eling-backend.exe");

        CliWrap.Command command;
        if (File.Exists(localExe))
        {
            logger.LogInformation("Using backend exe: {Path}", localExe);
            command = CliWrap.Cli.Wrap(localExe);
            logger.LogInformation(
                "Spawn mode: exe (inherits this process environment unchanged; launchSettings.json does not apply)");
        }
        else if (File.Exists(binExe))
        {
            logger.LogInformation("Using backend exe: {Path}", binExe);
            command = CliWrap.Cli.Wrap(binExe);
            logger.LogInformation(
                "Spawn mode: exe (inherits this process environment unchanged; launchSettings.json does not apply)");
        }
        else
        {
            // Fallback: dotnet run
            var backendCsProj = Path.Combine(repoRoot, "src", "backend", "Eling.Backend", "Eling.Backend.csproj");
            logger.LogInformation("Using dotnet run: {Project}", backendCsProj);
            command = CliWrap.Cli.Wrap("dotnet")
                .WithArguments(["run", "--project", backendCsProj, "-p:ElingSkipDashboard=true"]);
            // The one branch that can disagree with this process. `dotnet run`
            // reads Properties/launchSettings.json and applies it on top of
            // the inherited environment, so ASPNETCORE_ENVIRONMENT lands in
            // the child as Development even when it is unset here. The [env:]
            // field on this process is NOT the backend's environment; the
            // backend's own log line is authoritative.
            logger.LogInformation(
                "Spawn mode: dotnet run (launchSettings.json applies ASPNETCORE_ENVIRONMENT over the inherited value; read the backend log for the backend's environment)");
        }

        // Same long-lived-child pattern the frontend spawn uses: output goes
        // to the null device (the backend writes its own log file), the
        // console window stays hidden, and the process handle is captured
        // through configureProcess so the supervisor can kill the child.
        Process? childProcess = null;
        var spawn = command
            .WithWorkingDirectory(repoRoot)
            .WithEnvironmentVariables(env => env.Set("ELING_DASHBOARD_PORT", "4417"))
            .WithStandardOutputPipe(CliWrap.PipeTarget.Null)
            .WithStandardErrorPipe(CliWrap.PipeTarget.Null)
            .ExecuteAsync(
                startInfo =>
                {
                    startInfo.CreateNoWindow = true;
                    startInfo.UseShellExecute = false;
                },
                configureProcess: process => childProcess = process)
            .Task;
        _spawnedProcess = childProcess;
        if (_spawnedProcess is not null)
        {
            logger.LogInformation("Spawned backend PID {Pid}", _spawnedProcess.Id);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => KillSpawnedProcess();
        }

        // Nothing awaits the child; without this the failure is silent. A
        // non-zero exit surfaces through CliWrap as an exception; the only
        // routine non-zero exit is this supervisor's own kill on shutdown.
        _ = spawn.ContinueWith(
            task =>
            {
                if (task.Exception is not null)
                    logger.LogDebug("Backend process exited: {Error}", task.Exception.GetBaseException().Message);
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return Task.CompletedTask;
    }

    private static string FindRepoRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Eling.slnx")) ||
                Directory.Exists(Path.Combine(current.FullName, ".git")))
            {
                return current.FullName;
            }
            current = current.Parent;
        }
        return AppContext.BaseDirectory;
    }

    private void KillSpawnedProcess()
    {
        try
        {
            if (_spawnedProcess != null && !_spawnedProcess.HasExited)
            {
                logger.LogInformation("Killing spawned backend PID {Pid}", _spawnedProcess.Id);
                _spawnedProcess.Kill(entireProcessTree: true);
                _spawnedProcess.Dispose();
                _spawnedProcess = null;
            }
        }
        catch (Exception ex)
        {
            // Ignore during shutdown
            logger.LogDebug(ex, "KillSpawnedProcess failed; backend is left for the OS to reap");
        }
    }

    public void Dispose()
    {
        KillSpawnedProcess();
    }
}
