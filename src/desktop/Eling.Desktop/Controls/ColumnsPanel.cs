using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;

namespace Eling.Desktop.Controls;

/// <summary>
/// The cells of one table row. Each column gets the minimum width of its cell, and the wide ones
/// share what is left, so rows without knowledge of each other line up.
/// </summary>
public sealed class ColumnsPanel : Panel
{
    /// <summary>A narrower column, such as a key, does not grow.</summary>
    private const double FixedBelow = 100;

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, height = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(BaseWidth(child), availableSize.Height));
            width += BaseWidth(child);
            height = Math.Max(height, child.DesiredSize.Height);
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var growing = Children.Count(child => BaseWidth(child) >= FixedBelow);
        var extra = growing == 0 ? 0 : Math.Max(0, finalSize.Width - Children.Sum(BaseWidth)) / growing;
        double left = 0;
        foreach (var child in Children)
        {
            var width = BaseWidth(child) + (BaseWidth(child) >= FixedBelow ? extra : 0);
            child.Arrange(new Rect(left, 0, width, finalSize.Height));
            left += width;
        }

        return finalSize;
    }

    private static double BaseWidth(Control child) => ((child as ContentPresenter)?.Child ?? child).MinWidth;
}
