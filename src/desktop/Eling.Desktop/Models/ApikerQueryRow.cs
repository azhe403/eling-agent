using System;
using System.Collections.Generic;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>
/// One query parameter of the selected request, taken from the stored path's
/// template (<c>?q={{q}}&amp;page=2</c>): the name is the template's, the value
/// is editable and the switch decides whether the run sends it.
/// </summary>
public sealed class ApikerQueryRow : ReactiveObject
{
    private string _value;
    private bool _isEnabled = true;

    public ApikerQueryRow(string name, string value)
    {
        Name = name;
        _value = value;
    }

    public string Name { get; }

    public string Value
    {
        get => _value;
        set => this.RaiseAndSetIfChanged(ref _value, value);
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => this.RaiseAndSetIfChanged(ref _isEnabled, value);
    }

    /// <summary>
    /// The query rows a stored path implies. A templated value (<c>{{name}}</c>)
    /// starts empty: the placeholder is what the run fills, not text to send.
    /// </summary>
    public static IReadOnlyList<ApikerQueryRow> Parse(string? pathOrUrl)
    {
        var rows = new List<ApikerQueryRow>();
        var at = pathOrUrl?.IndexOf('?') ?? -1;
        if (pathOrUrl is null || at < 0 || at == pathOrUrl.Length - 1) return rows;

        foreach (var part in pathOrUrl[(at + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            var name = (eq < 0 ? part : part[..eq]).Trim();
            if (name.Length == 0) continue;
            var value = eq < 0 ? "" : part[(eq + 1)..];
            rows.Add(new ApikerQueryRow(name, IsTemplate(value) ? "" : value));
        }

        return rows;
    }

    private static bool IsTemplate(string value) =>
        value.TrimStart().StartsWith("{{", StringComparison.Ordinal) && value.TrimEnd().EndsWith("}}", StringComparison.Ordinal);
}
