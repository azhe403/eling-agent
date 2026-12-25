using Avalonia;
using Avalonia.Controls;
using Eling.Desktop.Formatting;

namespace Eling.Desktop.Controls;

/// <summary>
/// Renders a markdown message as selectable text. <see cref="Source"/> may grow many
/// times per second: finished blocks keep their controls and only the tail changes.
/// </summary>
public sealed class MarkdownMessageView : UserControl
{
    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<MarkdownMessageView, string?>(nameof(Source));

    private readonly MarkdownStreamParser _parser = new(MarkdownLog.Current);
    private readonly MarkdownBlockPanel _blocks = new();

    public MarkdownMessageView()
    {
        Content = _blocks;
    }

    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty)
        {
            _blocks.Update(_parser.Update(Source));
        }
    }
}
