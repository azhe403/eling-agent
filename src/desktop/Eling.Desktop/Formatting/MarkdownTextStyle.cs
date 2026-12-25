namespace Eling.Desktop.Formatting;

[Flags]
public enum MarkdownTextStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strikethrough = 4,
    Code = 8
}
