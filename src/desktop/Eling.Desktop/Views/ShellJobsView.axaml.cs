using Avalonia.Controls;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ShellJobsView : UserControl
{
    public ShellJobsView()
    {
        InitializeComponent();
        // The page is the visibility boundary: leaving it stops the retries,
        // opening it polls again at once.
        Loaded += (_, _) => (DataContext as ShellJobsViewModel)?.StartLiveRefresh();
        Unloaded += (_, _) => (DataContext as ShellJobsViewModel)?.StopLiveRefresh();
    }
}
