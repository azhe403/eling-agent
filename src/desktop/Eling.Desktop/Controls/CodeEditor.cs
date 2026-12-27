using System;
using Avalonia;
using Avalonia.Data;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;

namespace Eling.Desktop.Controls;

/// <summary>A code editor with line numbers and colours. Its text can be bound, which the editor below it does not offer.</summary>
public sealed class CodeEditor : TextEditor
{
    public static readonly StyledProperty<string?> CodeProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(Code), "", defaultBindingMode: BindingMode.TwoWay);

    /// <summary>The file extension of the language, such as <c>.json</c>; empty for plain text.</summary>
    public static readonly StyledProperty<string?> LanguageProperty =
        AvaloniaProperty.Register<CodeEditor, string?>(nameof(Language));

    private static readonly Lazy<RegistryOptions> SharedOptions = new(() => new RegistryOptions(ThemeName.DarkPlus));

    private TextMate.Installation? _textMateInstallation;

    public CodeEditor()
    {
        Classes.Add("code");
        TextArea.TextView.Margin = new Thickness(10, 0, 0, 0);
    }

    public string? Code { get => GetValue(CodeProperty); set => SetValue(CodeProperty, value); }

    public string? Language { get => GetValue(LanguageProperty); set => SetValue(LanguageProperty, value); }

    protected override Type StyleKeyOverride => typeof(TextEditor);

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (Code != Text) SetCurrentValue(CodeProperty, Text);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CodeProperty) ShowCode();
        else if (change.Property == LanguageProperty && _textMateInstallation is not null) ShowLanguage(_textMateInstallation);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _textMateInstallation = this.InstallTextMate(SharedOptions.Value);
        ShowLanguage(_textMateInstallation);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _textMateInstallation?.Dispose();
        _textMateInstallation = null;
    }

    /// <summary>Text from outside is another document, so undo must not bring back the one before it.</summary>
    private void ShowCode()
    {
        var code = Code ?? "";
        if (Text == code) return;
        Text = code;
        Document.UndoStack.ClearAll();
    }

    private void ShowLanguage(TextMate.Installation installation)
    {
        var language = string.IsNullOrEmpty(Language) ? null : SharedOptions.Value.GetLanguageByExtension(Language);
        installation.SetGrammar(language is null ? null : SharedOptions.Value.GetScopeByLanguageId(language.Id));
    }
}
