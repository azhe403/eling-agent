using Avalonia;
using Avalonia.Controls;
using Eling.Desktop.Controls;

namespace Eling.Desktop.Tests;

[Collection(AvaloniaCollection.Name)]
public sealed class SettingRowTests
{
    [Theory]
    [InlineData(600, 500, false)]
    [InlineData(260, 0, true)]
    public void Control_SitsAtTheRight_AndMovesBelowInANarrowRow(double width, double left, bool isBelow)
    {
        var description = new Border { Height = 30, MinWidth = 50 };
        var control = new Border { Height = 20, Width = 100 };
        var row = new SettingRow { Children = { description, control } };

        row.Measure(new Size(width, double.PositiveInfinity));
        row.Arrange(new Rect(0, 0, width, row.DesiredSize.Height));

        Assert.Equal(left, control.Bounds.X);
        Assert.Equal(isBelow, control.Bounds.Top >= description.Bounds.Bottom);
        Assert.True(control.Bounds.Right <= width);
    }
}
