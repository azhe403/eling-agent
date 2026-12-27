using System.Linq;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One query parameter of the request panel: a placeholder of the stored path
/// (<c>?p={{page}}</c> is shown as p and keyed page), or one added by hand.
/// </summary>
public sealed class ApikerQueryRow : ReactiveObject
{
    private readonly string _placeholderKey;
    private string _nameText;
    private string _valueText;
    private string _descriptionText = "";
    private bool _isEnabled = true;

    /// <summary>A parameter added by hand.</summary>
    public ApikerQueryRow(string name, string value)
        : this("", name, value, isExtra: true)
    {
    }

    private ApikerQueryRow(string key, string name, string value, bool isExtra)
    {
        _placeholderKey = key;
        _nameText = name;
        _valueText = value;
        IsExtra = isExtra;
    }

    public static ApikerQueryRow ForPlaceholder(ApikerQueryParameter parameter, string value) =>
        new(parameter.Key, parameter.Label, value, isExtra: false);

    public bool IsExtra { get; }

    public bool IsFixed => !IsExtra;

    public string Key => IsExtra ? Name.Trim() : _placeholderKey;

    public string Name
    {
        get => _nameText;
        set => this.RaiseAndSetIfChanged(ref _nameText, value ?? "");
    }

    public string Value
    {
        get => _valueText;
        set
        {
            this.RaiseAndSetIfChanged(ref _valueText, value ?? "");
            this.RaisePropertyChanged(nameof(TypeText));
            this.RaisePropertyChanged(nameof(TypeColor));
        }
    }

    public string Description
    {
        get => _descriptionText;
        set => this.RaiseAndSetIfChanged(ref _descriptionText, value ?? "");
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => this.RaiseAndSetIfChanged(ref _isEnabled, value);
    }

    /// <summary>The type the value reads as; it never changes what is sent.</summary>
    public string TypeText
    {
        get
        {
            var text = Value.Trim();
            if (bool.TryParse(text, out _)) return "boolean";
            var digits = text.StartsWith('-') ? text[1..] : text;
            return digits.Length > 0 && digits.All(char.IsAsciiDigit) ? "integer" : "string";
        }
    }

    public string TypeColor => TypeText switch
    {
        "integer" => "#a78bfa",
        "boolean" => "#fbbf24",
        _ => "#34d399"
    };
}
