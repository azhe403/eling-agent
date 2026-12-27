using System;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Eling.Desktop.Models;
using Eling.Desktop.ViewModels;

namespace Eling.Desktop.Views;

public partial class DatabasesView : UserControl
{
    public DatabasesView()
    {
        InitializeComponent();
        SqlEditorBox.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        SqlEditorBox.AddHandler(TextInputEvent, OnEditorTextInput, RoutingStrategies.Tunnel);
        SqlEditorBox.LostFocus += (_, _) =>
        {
            if (!SuggestionList.IsKeyboardFocusWithin) ViewModel?.Completion.Close();
        };
        SuggestionList.Tapped += (_, _) => AcceptSuggestion();
        // Escape leaves the row question without a change.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || ViewModel is not { } viewModel || !(viewModel.Data.IsDeleteAsked || viewModel.Data.IsReadOnlyNotice)) return;
            e.Handled = true;
            viewModel.Data.CloseQuestion();
        };
        // Escape leaves the delete question without a change.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || ViewModel is not { Files.IsDeleteAsked: true } viewModel) return;
            e.Handled = true;
            viewModel.Files.CancelDelete();
        };
        AttachedToVisualTree += (_, _) => Start();
        DataContextChanged += (_, _) => Start();
    }

    private DatabasesViewModel? ViewModel => DataContext as DatabasesViewModel;

    private DatabasesViewModel? _startedViewModel;

    private void Start()
    {
        if (TopLevel.GetTopLevel(this) is null || ViewModel is not { } viewModel) return;
        if (ReferenceEquals(viewModel, _startedViewModel)) return;
        _startedViewModel = viewModel;
        _ = viewModel.StartSqlFilesAsync();
    }

    private void OnTabClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ExplorerTab tab) _ = ViewModel?.ActivateTabAsync(tab);
    }

    private void OnTabClosed(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ExplorerTab tab) _ = ViewModel?.CloseTabAsync(tab);
    }

    private void OnCopyDdl(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { DdlText.Length: > 0 } viewModel) _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(viewModel.DdlText);
    }

    /// <summary>The right-click menu of a tree row; group folders have none.</summary>
    private void OnNodeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (ViewModel is not { } viewModel || sender is not Control { DataContext: DatabaseTreeNode { IsGroup: false } node } row) return;
        var menu = new ContextMenu();
        void Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        if (node.Kind == DatabaseNodeKind.Table)
        {
            Add("Open data", () => _ = viewModel.OpenDataAsync(node));
            Add("Query table", () => _ = viewModel.QueryTableAsync(node));
        }

        Add("Edit connection", () => viewModel.Manager.Edit(node.Connection));
        Add("Refresh schema", () => _ = viewModel.RefreshNodeAsync(node));
        Add("Delete connection", () => viewModel.Manager.AskDelete(node.Connection));
        menu.Open(row);
        e.Handled = true;
    }

    private void OnNewSqlFile(object? sender, EventArgs e) => _ = ViewModel?.NewSqlFileAsync();

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel) return;
        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (control && e.Key == Key.Enter)
        {
            viewModel.Completion.Close();
            _ = viewModel.RunQueryCommand.Execute().ToTask();
        }
        else if (control && e.Key == Key.Space)
        {
            _ = viewModel.CompleteAsync(SqlEditorBox.CaretOffset);
        }
        else if (!viewModel.Completion.IsOpen)
        {
            return;
        }
        else if (e.Key is Key.Down or Key.Up)
        {
            viewModel.Completion.Move(e.Key == Key.Down ? 1 : -1);
        }
        else if (e.Key is Key.Enter or Key.Tab)
        {
            AcceptSuggestion();
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.Completion.Close();
        }
        else
        {
            if (e.Key is Key.Left or Key.Right or Key.Home or Key.End) viewModel.Completion.Close();
            return;
        }

        e.Handled = true;
    }

    private void OnEditorTextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text is not { Length: > 0 } text) return;
        var last = text[^1];
        if (char.IsLetterOrDigit(last) || last is '_' or '.' or ' ')
        {
            // After the editor has taken the character.
            Dispatcher.UIThread.Post(() => _ = ViewModel?.CompleteAsync(SqlEditorBox.CaretOffset));
        }
        else
        {
            ViewModel?.Completion.Close();
        }
    }

    private void AcceptSuggestion()
    {
        if (ViewModel?.Completion.Accept(SqlEditorBox.Text, SqlEditorBox.CaretOffset) is not { } edit) return;
        SqlEditorBox.Document.Text = edit.Text;
        SqlEditorBox.CaretOffset = edit.Caret;
        SqlEditorBox.Focus();
    }
}
