using System;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ApikerRequestPanel : UserControl
{
    public ApikerRequestPanel()
    {
        InitializeComponent();
        // Tunnelled, so the body editor does not take the Enter for a new line first.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || DataContext is not ApikerViewModel page) return;
            e.Handled = true;
            page.SendRequestCommand.Execute().Subscribe();
        }, RoutingStrategies.Tunnel);
        NewPreset.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            SavePreset_Click(this, e);
        };
    }

    private void ShowRequest_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is ApikerViewModel page) page.SelectedPreset = null;
    }

    private void SelectPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApikerPresetRow preset } && DataContext is ApikerViewModel page) page.SelectedPreset = preset;
    }

    private void RemoveQuery_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApikerQueryRow row } && DataContext is ApikerViewModel page) page.RemoveQueryParam(row);
    }

    private void RemoveField_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApikerFormRow row } && DataContext is ApikerViewModel page) page.RemoveFormField(row);
    }

    /// <summary>The flyout closes once the preset is saved; a failed save keeps the typed name in it.</summary>
    private async void SavePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ApikerViewModel page) return;
        await page.SavePresetCommand.Execute().FirstAsync().ToTask();
        if (page.NewPresetName.Length == 0) SavePresetButton.Flyout?.Hide();
    }
}
