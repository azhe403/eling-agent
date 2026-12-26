using Avalonia.Controls;
using Eling.Desktop.Models;
using Eling.Desktop.Views;

namespace Eling.Desktop.Tests;

/// <summary>The chat view must load from its XAML, with a template for every kind of row.</summary>
[Collection(AvaloniaCollection.Name)]
public class ChatViewTests
{
    [Fact]
    public void Constructs_FromItsXaml_WithATemplatePerRowKind()
    {
        var view = new ChatView();
        var approval = new StreamApproval("a1", "t1", "shell", """{"command":"ls"}""", null);
        ChatMessageRow[] rows =
        [
            new("User", "hi"),
            new ChatThinkingRow(),
            new ChatToolRow("t1", "shell", null),
            new ChatApprovalRow(approval, (_, _) => Task.FromResult<string?>(null))
        ];

        var templates = view.FindControl<ItemsControl>("MessagesItemsControl")!.DataTemplates;

        var matched = rows.Select(row => templates.First(template => template.Match(row))).ToList();
        Assert.Equal(rows.Length, matched.Distinct().Count());
        Assert.NotNull(view.FindControl<TextBox>("InputBox"));
        Assert.NotNull(view.FindControl<Button>("StopButton"));
        Assert.NotNull(view.FindControl<ChatProviderPickerView>("PickerPanel"));
        Assert.NotNull(view.FindControl<Button>("FixProviderButton"));
    }

    [Fact]
    public void Settings_ConstructsFromItsXaml()
    {
        var view = new SettingsView();

        Assert.NotNull(view.FindControl<WrapPanel>("SectionList"));
        Assert.NotNull(view.FindControl<ChatProvidersView>("ProvidersPanel"));
    }
}
