using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Eling.Desktop.Views;

/// <summary>
/// First-run question: should closing the window keep Eling in the tray?
/// Returns true / false through <see cref="Window.ShowDialog{TResult}"/>; the
/// caller stores the answer so the question is asked only once.
/// </summary>
public partial class CloseToTrayDialog : Window
{
    public CloseToTrayDialog()
    {
        InitializeComponent();
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void KeepInTray_Click(object? sender, RoutedEventArgs e) => Close(true);

    private void ExitOnClose_Click(object? sender, RoutedEventArgs e) => Close(false);
}
