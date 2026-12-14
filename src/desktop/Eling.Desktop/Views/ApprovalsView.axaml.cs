using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Eling.Desktop.Views;

public partial class ApprovalsView : UserControl
{
    public ApprovalsView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
