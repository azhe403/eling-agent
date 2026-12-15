using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Eling.Desktop.Views;

public partial class JudgeView : UserControl
{
    public JudgeView()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }
}
