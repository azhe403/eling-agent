using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace Eling.Desktop.Controls;

/// <summary>
/// A description on the left and its control on the right. The control goes below when the
/// row is too narrow for both, so nothing is cut off in a small window.
/// </summary>
public sealed class SettingRow : Panel
{
    private const double Gap = 14;
    private const double StackGap = 8;
    private const double MinDescriptionWidth = 200;

    private bool _isStacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Visible() is not [var description, var control])
        {
            _isStacked = true;
            return MeasureStack(availableSize);
        }

        control.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        var left = availableSize.Width - control.DesiredSize.Width - Gap;
        _isStacked = left < MinDescriptionWidth;
        if (_isStacked) return MeasureStack(availableSize);

        description.Measure(new Size(left, availableSize.Height));
        return new Size(
            description.DesiredSize.Width + Gap + control.DesiredSize.Width,
            Math.Max(description.DesiredSize.Height, control.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (!_isStacked && Visible() is [var description, var control])
        {
            var width = control.DesiredSize.Width;
            description.Arrange(new Rect(0, 0, Math.Max(0, finalSize.Width - width - Gap), finalSize.Height));
            control.Arrange(new Rect(finalSize.Width - width, 0, width, finalSize.Height));
            return finalSize;
        }

        var top = 0.0;
        foreach (var child in Visible())
        {
            child.Arrange(new Rect(0, top, Math.Min(finalSize.Width, child.DesiredSize.Width), child.DesiredSize.Height));
            top += child.DesiredSize.Height + StackGap;
        }

        return finalSize;
    }

    private Control[] Visible() => [.. Children.Where(child => child.IsVisible)];

    private Size MeasureStack(Size availableSize)
    {
        var size = default(Size);
        foreach (var child in Visible())
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            size = new Size(
                Math.Max(size.Width, child.DesiredSize.Width),
                size.Height + (size.Height > 0 ? StackGap : 0) + child.DesiredSize.Height);
        }

        return size;
    }
}
