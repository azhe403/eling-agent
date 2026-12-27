using Avalonia;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.Models;

/// <summary>One drawn row of the key tree: a prefix folder, or a key.</summary>
public sealed class RedisTreeRow : ReactiveObject
{
    private string _detail = "";
    private bool _isSelected;

    public RedisTreeRow(
        int depth,
        string label,
        string path,
        RedisKeyDto? leaf = null,
        bool isExpanded = false)
    {
        Label = label;
        Path = path;
        Leaf = leaf;
        IsExpanded = isExpanded;
        Indent = new Thickness(depth * 14, 0, 0, 0);
    }

    public string Label { get; }

    /// <summary>The full key, or the full prefix of a folder.</summary>
    public string Path { get; }

    /// <summary>The key as the page reported it; null for a folder.</summary>
    public RedisKeyDto? Leaf { get; }

    public Thickness Indent { get; }

    public bool IsKey => Leaf is not null;

    public bool IsFolder => Leaf is null;

    public bool IsExpanded { get; }

    public bool IsCollapsed => IsFolder && !IsExpanded;

    public bool IsOpenFolder => IsFolder && IsExpanded;

    public bool IsGone => Leaf is { Gone: true } or { Expired: true };

    public double LabelOpacity => IsGone ? 0.6 : 1;

    /// <summary>Type and TTL of a key; it counts down every second.</summary>
    public string Detail
    {
        get => _detail;
        set => this.RaiseAndSetIfChanged(ref _detail, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => this.RaiseAndSetIfChanged(ref _isSelected, value);
    }
}
