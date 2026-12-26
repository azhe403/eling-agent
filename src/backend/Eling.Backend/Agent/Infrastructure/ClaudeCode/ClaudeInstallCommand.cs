namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// Anthropic's official installer. Everything here is fixed, and it runs in a private folder: the script
/// is saved there first, so a download that breaks off is never run in part.
/// </summary>
public sealed record ClaudeInstallCommand(
    string ProgramPath,
    IReadOnlyList<string> Arguments)
{
    /// <summary>One stream keeps the errors in their place between the other lines.</summary>
    private const string BashScript =
        "exec 2>&1; set -euo pipefail; curl -fsSL --proto '=https' https://claude.ai/install.sh -o install.sh; bash install.sh";

    /// <summary>Windows PowerShell may not offer TLS 1.2 by itself, and its progress bar slows the download.</summary>
    private const string PowerShellScript =
        "$ErrorActionPreference = 'Stop'; $ProgressPreference = 'SilentlyContinue'; "
        + "[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; "
        + "Invoke-RestMethod -Uri 'https://claude.ai/install.ps1' -OutFile 'install.ps1'; "
        + "Invoke-Expression (Get-Content -Raw -LiteralPath 'install.ps1')";

    public static ClaudeInstallCommand ForUnix(string bashPath) => new(bashPath, ["-c", BashScript]);

    public static ClaudeInstallCommand ForWindows(string systemDirectory) => new(
        Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
        ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", PowerShellScript]);
}
