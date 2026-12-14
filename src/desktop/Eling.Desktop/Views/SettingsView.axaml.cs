using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private bool _closeToTrayWired;

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        var box = this.FindControl<TextBox>("ApiKeyBox");
        if (box != null)
        {
            box.TextChanged += (_, _) =>
            {
                if (DataContext is SettingsViewModel vm)
                {
                    vm.ApiKey = box.Text ?? "";
                }
            };
        }

        if (DataContext is SettingsViewModel vm2)
        {
            await vm2.LoadAsync();
            WireCloseToTrayToggle(vm2);
        }
    }

    /// <summary>
    /// IsChecked is unbound on purpose: the toggle is seeded from the VM once and
    /// its IsCheckedChanged event (which fires only after the value actually
    /// changed) is the single write-back path.
    /// </summary>
    private void WireCloseToTrayToggle(SettingsViewModel vm)
    {
        if (_closeToTrayWired)
        {
            return;
        }

        var toggle = this.FindControl<ToggleSwitch>("CloseToTrayToggle");
        if (toggle is null)
        {
            return;
        }

        _closeToTrayWired = true;
        toggle.IsChecked = vm.CloseToTray;
        toggle.IsCheckedChanged += (_, _) => vm.SetCloseToTray(toggle.IsChecked == true);
    }
}
