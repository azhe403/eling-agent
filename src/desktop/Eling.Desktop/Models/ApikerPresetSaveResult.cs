namespace Eling.Desktop.Models;

public sealed record ApikerPresetSaveResult(
    ApikerPresetDto? Preset,
    bool IsConflict);
