using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ApikerView : UserControl
{
    public ApikerView()
    {
        InitializeComponent();
        DialogOverlay.PropertyChanged += (_, e) => FocusOnOpen(e, () => DialogName.IsEffectivelyVisible ? DialogName : DialogCancel);
        EndpointOverlay.PropertyChanged += (_, e) => FocusOnOpen(e, () => EndpointPath);
        DialogName.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _ = (DataContext as ApikerViewModel)?.Dialog.ConfirmAsync();
        };
        PresetNameOverlay.PropertyChanged += (_, e) => FocusOnOpen(e, () => PresetName);
        PresetDeleteOverlay.PropertyChanged += (_, e) => FocusOnOpen(e, () => PresetKeep);
        // A click on a module opens or closes it; its settings open from its menu.
        Tree.Tapped += (_, e) =>
        {
            if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
            if ((source as StyledElement)?.DataContext is ApikerTreeRow { IsModule: true, CanExpand: true } row && DataContext is ApikerViewModel model)
            {
                model.ToggleModuleCommand.Execute(row).Subscribe();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || DataContext is not ApikerViewModel page) return;
            if (page.Dialog.IsOpen) page.Dialog.Close();
            else if (page.IsNewEndpointOpen) page.CancelNewEndpoint();
            else if (page.ShowPresetNameDialog || page.ShowDeletePresetDialog) page.ClosePresetDialogs();
            else return;
            e.Handled = true;
        };
    }

    /// <summary>A question without a text box gives Cancel the focus, so that Enter never deletes anything.</summary>
    private static void FocusOnOpen(AvaloniaPropertyChangedEventArgs change, Func<Control> target)
    {
        if (change.Property != IsVisibleProperty || change.NewValue is not true) return;
        Dispatcher.UIThread.Post(() => target().Focus(), DispatcherPriority.Loaded);
    }

    /// <summary>
    /// The file picker lives in the view; the page saves the chosen file in
    /// place of the source's document (same source, position and name).
    /// </summary>
    private async void ReimportSourceFile_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ApikerSourceRow row } || DataContext is not ApikerViewModel viewModel)
        {
            return;
        }

        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null)
        {
            return;
        }

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Choose an OpenAPI JSON file",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }],
        });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        await viewModel.ReimportSourceFileAsync(row, path);
    }

    private async void DeleteSource_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ApikerSourceRow row } && DataContext is ApikerViewModel viewModel)
        {
            await viewModel.DeleteSourceAsync(row);
        }
    }
}
