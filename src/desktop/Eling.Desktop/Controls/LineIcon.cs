using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Eling.Desktop.Controls;

/// <summary>
/// An icon drawn as lines on a 24 by 24 grid, as the web dashboard's icons are. It takes the
/// colour of the text around it.
/// </summary>
public sealed class LineIcon : Control
{
    private const double GridSize = 24;
    private const double LineWidth = 2;

    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<LineIcon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<LineIcon>();

    static LineIcon()
    {
        AffectsRender<LineIcon>(DataProperty, ForegroundProperty);
        WidthProperty.OverrideDefaultValue<LineIcon>(16);
        HeightProperty.OverrideDefaultValue<LineIcon>(16);
    }

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Foreground is not { } brush) return;
        using var scale = context.PushTransform(Matrix.CreateScale(Bounds.Width / GridSize, Bounds.Height / GridSize));
        context.DrawGeometry(null, new Pen(brush, LineWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), data);
    }
}
