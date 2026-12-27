using Avalonia.Controls;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class CommitLeaseView : UserControl
{
    public CommitLeaseView()
    {
        InitializeComponent();
    }

    private void OnRelease(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CommitLeaseViewModel page && sender is Control { DataContext: ActiveLeaseRow row })
        {
            _ = page.ReleaseAsync(row);
        }
    }
}
