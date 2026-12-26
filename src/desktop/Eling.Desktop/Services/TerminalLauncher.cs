using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CliWrap;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// Opens a terminal window that runs a script from a private file. A file, because its path is the only
/// argument a terminal then has to hand over: some change dollar signs in arguments, and Terminal on
/// macOS takes no command at all.
/// </summary>
public sealed class TerminalLauncher(
    ILogger<TerminalLauncher> logger,
    Func<string, string?>? findProgram = null,
    Func<Command, Task<int?>>? run = null) : ITerminalLauncher
{
    private const string WindowsFileVariable = "ELING_TERMINAL_FILE";

    /// <summary>Runs the program without a connection to Eling, so it stays open when Eling closes.</summary>
    private const string DetachedStart = "exec \"$@\" </dev/null >/dev/null 2>&1";

    /// <summary>A terminal that cannot open a window ends before this; one that opened usually keeps running.</summary>
    private static readonly TimeSpan StartTime = TimeSpan.FromSeconds(2);

    private readonly Func<string, string?> _findProgram = findProgram ?? FindInPath;
    private readonly Func<Command, Task<int?>> _run = run ?? RunAsync;

    public async Task<string?> StartAsync(string script)
    {
        string file;
        try
        {
            file = await WriteAsync(script);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The script for the terminal could not be written");
            return "The command for the terminal could not be written to a temporary file.";
        }

        var reason = "No terminal program was found on this computer.";
        foreach (var (name, start) in FindTerminals(file))
        {
            try
            {
                var exitCode = await _run(start);
                // The script removes its file first, so a missing file means that it did run.
                if (exitCode is null or 0 || !File.Exists(file))
                {
                    logger.LogInformation("Opened a terminal with {Terminal}", name);
                    return null;
                }

                logger.LogWarning("{Terminal} did not open a window, exit code {ExitCode}", name, exitCode);
                reason = $"{name} could not open a window (exit code {exitCode}).";
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                logger.LogWarning(ex, "{Terminal} could not be started", name);
                reason = $"{name} could not be started.";
            }
        }

        Delete(file);
        return reason;
    }

    private IEnumerable<KeyValuePair<string, Command>> FindTerminals(string file)
    {
        if (OperatingSystem.IsWindows())
        {
            var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            // "start" gives it a window of its own. The path comes from a variable, because cmd replaces
            // percent signs also between quotes, but not in what it put in place of a variable.
            var environment = ClaudeEnvironment.Removed();
            environment[WindowsFileVariable] = file;
            var command = Create(Path.Combine(Environment.SystemDirectory, "cmd.exe"), environment)
                .WithArguments($"/d /s /c \"start \"Eling\" \"{powerShell}\" -NoProfile -ExecutionPolicy Bypass -File \"%{WindowsFileVariable}%\"\"");
            return [new("PowerShell", command)];
        }

        if (OperatingSystem.IsMacOS())
        {
            return [CreateDetached("Terminal", "/usr/bin/open", ["-a", "Terminal", file])];
        }

        return LinuxTerminals.Names
            .Select(name => new KeyValuePair<string, string?>(name, _findProgram(name)))
            .Where(terminal => terminal.Value is not null)
            .Select(terminal => CreateDetached(terminal.Key, terminal.Value!, LinuxTerminals.ArgumentsFor(terminal.Key, "bash", file)));
    }

    private static KeyValuePair<string, Command> CreateDetached(string name, string program, IReadOnlyList<string> arguments) =>
        new(name, Create("/bin/sh", ClaudeEnvironment.Removed()).WithArguments(["-c", DetachedStart, "sh", program, .. arguments]));

    private static Command Create(string program, IReadOnlyDictionary<string, string?> environment) => Cli.Wrap(program)
        .WithEnvironmentVariables(environment)
        .WithWorkingDirectory(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))
        .WithValidation(CommandResultValidation.None);

    /// <summary>In a new folder that only this user can open.</summary>
    private static async Task<string> WriteAsync(string script)
    {
        var folder = Directory.CreateTempSubdirectory("eling-terminal-").FullName;
        if (OperatingSystem.IsWindows())
        {
            var windowsFile = Path.Combine(folder, "claude-sign-in.ps1");
            // Windows PowerShell reads a file without this mark in the system's old code page.
            await File.WriteAllTextAsync(windowsFile, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return windowsFile;
        }

        // Terminal on macOS starts files with this ending, when they can be executed.
        var file = Path.Combine(folder, "claude-sign-in.command");
        await File.WriteAllTextAsync(file, script);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return file;
    }

    private void Delete(string file)
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The script for the terminal could not be removed");
        }
    }

    /// <summary>The exit code, or null while the terminal keeps running. Nobody waits for that end.</summary>
    private static async Task<int?> RunAsync(Command command)
    {
        var running = command.ExecuteAsync().Task;
        return await Task.WhenAny(running, Task.Delay(StartTime)) == running ? (await running).ExitCode : null;
    }

    private static string? FindInPath(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
}
