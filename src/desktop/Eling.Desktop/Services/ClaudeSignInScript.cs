using System;
using System.Linq;

namespace Eling.Desktop.Services;

/// <summary>
/// The script that runs Claude Code's own sign-in in a terminal window. It removes its own file and unsets
/// the inherited variables itself, because some terminals run it in an older process that has an
/// environment of its own.
/// </summary>
public static class ClaudeSignInScript
{
    private static readonly string[] ProgramNames = ["claude", "claude.exe", "claude.cmd"];

    private static readonly string UnixStart = $$"""
        #!/bin/bash
        rm -f -- "$0"
        rmdir -- "${0%/*}" 2>/dev/null
        unset ${!{{ClaudeEnvironment.Prefix}}@} {{string.Join(' ', ClaudeEnvironment.ApiVariables)}}
        cd -- "$HOME" || cd /
        # Ctrl+C ends the command, not this window.
        trap : INT

        finish() {
          printf '\n%s\n' "$1"
          printf 'Press Enter to close this window. '
          read -r _
          exit 0
        }

        sign_in() {
          printf '\nEling Agent opened the sign-in of Claude Code for you.\n'
          printf 'The browser page says "Claude Code", not "Eling". That is correct:\n'
          printf 'you sign in to Claude Code itself, and Eling never sees your sign-in.\n\n'
          if "$1" auth login; then
            finish 'Signed in. You can go back to Eling.'
          fi
          finish 'The sign-in did not work. You can go back to Eling and try again.'
        }

        """;

    private static readonly string WindowsStart = $$"""
        Remove-Item -LiteralPath $PSCommandPath -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $PSScriptRoot -Force -ErrorAction SilentlyContinue
        $api = {{string.Join(", ", ClaudeEnvironment.ApiVariables.Select(name => $"'{name}'"))}}
        Get-ChildItem Env: | Where-Object { $_.Name -like '{{ClaudeEnvironment.Prefix}}*' -or $api -contains $_.Name } |
            ForEach-Object { Remove-Item -LiteralPath "Env:$($_.Name)" }
        Set-Location -LiteralPath ([Environment]::GetFolderPath('UserProfile'))

        function Finish($text) {
            Write-Host ''
            Write-Host $text
            [void](Read-Host 'Press Enter to close this window')
            exit 0
        }

        function SignIn($program) {
            Write-Host ''
            Write-Host 'Eling Agent opened the sign-in of Claude Code for you.'
            Write-Host 'The browser page says "Claude Code", not "Eling". That is correct:'
            Write-Host 'you sign in to Claude Code itself, and Eling never sees your sign-in.'
            Write-Host ''
            $global:LASTEXITCODE = 1
            try { & $program auth login } catch { Write-Host $_ }
            if ($LASTEXITCODE -eq 0) { Finish 'Signed in. You can go back to Eling.' }
            Finish 'The sign-in did not work. You can go back to Eling and try again.'
        }

        """;

    /// <summary>The sign-in as the user can paste it into a terminal.</summary>
    public static string Command(string program, bool isWindows) =>
        isWindows ? $"& {QuoteWindows(program)} auth login" : $"{QuoteUnix(program)} auth login";

    public static string Create(string program, bool isWindows) => isWindows
        ? Normalize(WindowsStart) + $"SignIn {QuoteWindows(program)}\n"
        : Normalize(UnixStart) + $"sign_in {QuoteUnix(program)}\n";

    /// <summary>Only a full path to a file with Claude Code's name is started; the path comes from the backend.</summary>
    public static bool IsProgramPath(string path) =>
        (path.StartsWith('/') || IsWindowsPath(path))
        && !path.Contains('\0')
        && ProgramNames.Contains(path[(path.LastIndexOfAny(IsWindowsPath(path) ? ['/', '\\'] : ['/']) + 1)..], StringComparer.OrdinalIgnoreCase);

    public static bool IsWindowsPath(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 2 && char.IsAsciiLetter(path[0]) && path[1] == ':' && (path[2] is '\\' or '/'));

    /// <summary>Nothing is special inside single quotes, except the quote itself.</summary>
    private static string QuoteUnix(string text) => $"'{text.Replace("'", @"'\''")}'";

    /// <summary>PowerShell takes the typographic quotes for a single quote too; doubled, each stands for itself.</summary>
    private static string QuoteWindows(string text) =>
        $"'{string.Concat(text.Select(c => c is '\'' or '\u2018' or '\u2019' or '\u201A' or '\u201B' ? $"{c}{c}" : c.ToString()))}'";

    /// <summary>Bash does not accept the line endings of a Windows checkout.</summary>
    private static string Normalize(string script) => script.Replace("\r\n", "\n");
}
