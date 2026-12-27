using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

/// <summary>The SQL file list above the editor.</summary>
public partial class SqlFilesView : UserControl
{
    public SqlFilesView()
    {
        InitializeComponent();
        RenameBox.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter) OnConfirmRename(this, e);
            else OnCancelRename(this, e);
        };
        NewButton.Click += (_, _) => NewRequested?.Invoke(this, EventArgs.Empty);
    }

    private SqlFilesViewModel? Files => DataContext as SqlFilesViewModel;

    private void OnOpenFile(object? sender, RoutedEventArgs e)
    {
        if (Files is { } files && sender is Control { DataContext: SqlFileTab tab }) files.Active = tab;
    }

    /// <summary>The question is about the open file, so this one is opened first.</summary>
    private async void OnDeleteFile(object? sender, RoutedEventArgs e)
    {
        if (Files is not { } files || sender is not Control { DataContext: SqlFileTab tab }) return;
        await files.OpenAsync(tab);
        await files.AskDeleteAsync();
    }

    private void OnRenameFile(object? sender, TappedEventArgs e)
    {
        RenameRow.IsVisible = true;
        RenameBox.Focus();
        RenameBox.SelectAll();
    }

    private void OnConfirmRename(object? sender, RoutedEventArgs e)
    {
        RenameRow.IsVisible = false;
        _ = Files?.RenameAsync();
    }

    private void OnCancelRename(object? sender, RoutedEventArgs e)
    {
        RenameRow.IsVisible = false;
        if (Files is { Active: { } tab } files) files.NameDraft = tab.Name;
    }

    /// <summary>The page creates the file, because it knows the connection picked in the tree.</summary>
    public event EventHandler? NewRequested;
}
