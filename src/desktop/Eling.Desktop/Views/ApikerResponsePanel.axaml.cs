using System;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class ApikerResponsePanel : UserControl
{
    private ApikerViewModel? _watchedViewModel;

    public ApikerResponsePanel()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Watch(DataContext as ApikerViewModel);
    }

    /// <summary>A failed run has only the actual request to show, so another tab cannot stay chosen.</summary>
    private void Watch(ApikerViewModel? page)
    {
        if (_watchedViewModel is not null) _watchedViewModel.PropertyChanged -= OnPageChanged;
        _watchedViewModel = page;
        if (page is not null) page.PropertyChanged += OnPageChanged;
    }

    private void OnPageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(ApikerViewModel.ActiveTab) or nameof(ApikerViewModel.IsSending))) return;
        var response = _watchedViewModel?.ActiveTab?.Response;
        if (response is { IsFailure: true }) CurlTab.IsChecked = true;
        else if (response is not null && CurlTab.IsChecked != true && HeadersTab.IsChecked != true) BodyTab.IsChecked = true;
        CopyButton.Content = "Copy";
    }

    private void Pretty_Click(object? sender, RoutedEventArgs e) => ShowRaw(sender, isRaw: false);

    private void Raw_Click(object? sender, RoutedEventArgs e) => ShowRaw(sender, isRaw: true);

    private void ShowRaw(object? sender, bool isRaw)
    {
        if ((DataContext as ApikerViewModel)?.ActiveTab?.Response is not { } response) return;
        response.IsRaw = isRaw;
        // A click on the chosen one must not leave it unchecked.
        if (sender is Avalonia.Controls.Primitives.ToggleButton button) button.IsChecked = true;
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as ApikerViewModel)?.ActiveTab?.Response is not { } response) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) throw new InvalidOperationException("There is no clipboard.");
            await clipboard.SetTextAsync(response.Curl);
            CopyButton.Content = "Copied";
        }
        catch (Exception ex)
        {
            (DataContext as ApikerViewModel)?.ReportViewFailure(ex, "Could not copy the curl command.");
        }
    }

    /// <summary>The dialog picks the file; the page writes the exact bytes it already holds.</summary>
    private async void Download_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not ApikerViewModel page || page.ActiveTab?.Response is not { } response) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var extension = System.IO.Path.GetExtension(response.DownloadFileName);
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save the response body",
            SuggestedFileName = response.DownloadFileName,
            DefaultExtension = extension.Length > 1 ? extension[1..] : null,
        });
        if (file?.TryGetLocalPath() is { } path) await page.SaveResponseToFileAsync(path);
    }
}
