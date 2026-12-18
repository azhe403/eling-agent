using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ApikerView : UserControl
{
    public ApikerView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Saves the binary response body: the dialog picks the file, the page
    /// writes the exact bytes it already holds.
    /// </summary>
    private async void DownloadResponse_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ApikerViewModel viewModel) return;
        var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
        if (storage is null) return;

        var extension = System.IO.Path.GetExtension(viewModel.DownloadFileName);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the response body",
            SuggestedFileName = viewModel.DownloadFileName,
            DefaultExtension = extension.Length > 1 ? extension[1..] : null,
        });
        var path = file?.TryGetLocalPath();
        if (path is null) return;

        await viewModel.SaveResponseToFileAsync(path);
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
