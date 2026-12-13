using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class CodebaseView : UserControl
{
    public CodebaseView()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (DataContext is CodebaseViewModel vm)
            {
                await vm.LoadAsync();
            }
        };
    }

    private void InitializeComponent()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CodebaseViewModel vm)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Enter:
                // Enter searches at once instead of waiting out the debounce.
                _ = vm.SearchNowAsync();
                e.Handled = true;
                break;
            case Key.Escape when vm.IsFileOpen:
                vm.CloseFilePanel();
                e.Handled = true;
                break;
        }
    }
}
