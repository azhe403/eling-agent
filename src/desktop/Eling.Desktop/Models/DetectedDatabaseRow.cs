using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>A detected connection with its tick box in the import dialog.</summary>
public sealed class DetectedDatabaseRow(DetectedDatabaseDto detected) : ReactiveObject
{
    private bool _isSelected;

    public string SettingsKey => detected.SettingsKey;

    public string Target => detected.SourceFile is { Length: > 0 } file
        ? $"{file} → {detected.Name}"
        : $"→ {detected.Name}";

    public string Masked => detected.MaskedConnectionString ?? "";

    public string Rejection => detected.RejectionReason ?? "";

    public bool HasRejection => Rejection.Length > 0;

    /// <summary>A key with no known provider cannot be imported.</summary>
    public bool CanSelect => detected.Provider is not null;

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}
