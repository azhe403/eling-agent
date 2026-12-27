using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One editable row of an urlencoded or multipart body.</summary>
public sealed class ApikerFormRow : ReactiveObject
{
    private string _nameText;
    private string _valueText;
    private bool _isEnabled;
    private bool _isFile;

    public ApikerFormRow(ApikerFormFieldInput? field = null)
    {
        _nameText = field?.Name ?? "";
        _valueText = field?.Value ?? "";
        _isEnabled = field?.Enabled ?? true;
        _isFile = field?.IsFile ?? false;
    }

    public string Name { get => _nameText; set => this.RaiseAndSetIfChanged(ref _nameText, value ?? ""); }

    public string Value { get => _valueText; set => this.RaiseAndSetIfChanged(ref _valueText, value ?? ""); }

    public bool IsEnabled { get => _isEnabled; set => this.RaiseAndSetIfChanged(ref _isEnabled, value); }

    public bool IsFile { get => _isFile; set => this.RaiseAndSetIfChanged(ref _isFile, value); }

    public ApikerFormFieldInput ToInput() => new(Name, Value, IsEnabled, IsFile);
}
