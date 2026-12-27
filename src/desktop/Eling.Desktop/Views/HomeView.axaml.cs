using System.Linq;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;

namespace Eling.Desktop.Views;

public partial class HomeView : UserControl
{
    /// <summary>Below this width the numbers go in two columns and the side cards below the lists.</summary>
    private const double NarrowWidth = 760;

    public HomeView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => Arrange();
        VitalList.LayoutUpdated += (_, _) => Arrange();
    }

    private void Arrange()
    {
        var isNarrow = Bounds.Width < NarrowWidth;
        if (VitalList.GetVisualDescendants().OfType<UniformGrid>().FirstOrDefault() is { } grid) grid.Columns = isNarrow ? 2 : 3;
        Grid.SetColumn(SideCards, isNarrow ? 0 : 1);
        Grid.SetRow(SideCards, isNarrow ? 1 : 0);
        CardGrid.ColumnDefinitions[1].Width = isNarrow ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
    }
}
