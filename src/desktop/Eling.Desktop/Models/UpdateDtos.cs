namespace Eling.Desktop.Models;

public sealed record UpdateResultDto(
    string Status,
    string Message,
    string? NextStep,
    string? LatestVersion);

public sealed record UpdateInstallDto(
    string Phase,
    int Percent,
    string? Message,
    bool Running,
    UpdateResultDto? Result);

public sealed record LastUpdateDto(
    string FromVersion,
    string InstalledVersion,
    string Status);

public sealed record UpdateStatusDto(
    string CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string? ReleaseUrl,
    string? InstalledVersion,
    bool RestartRequired,
    bool InstallSupported,
    LastUpdateDto? LastUpdate,
    UpdateInstallDto? Install);
