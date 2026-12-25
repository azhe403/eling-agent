using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Eling.Desktop.Controls;

/// <summary>Colors and fonts of the chat transcript, shared by the markdown controls.</summary>
internal static class MarkdownTheme
{
    public const double BodyFontSize = 13.5;
    public const double CodeFontSize = 12;

    public static readonly FontFamily BodyFont = new("Inter,Segoe UI,sans-serif");
    public static readonly FontFamily CodeFont = new("Cascadia Code,Consolas,Menlo,monospace");

    public static readonly IBrush Text = Brush("#f8fafc");
    public static readonly IBrush MutedText = Brush("#94a3b8");
    public static readonly IBrush Link = Brush("#60a5fa");
    public static readonly IBrush InlineCodeText = Brush("#a5d6a7");
    public static readonly IBrush InlineCodeBackground = Brush("#1f2430");
    public static readonly IBrush CodeText = Brush("#e2e8f0");
    public static readonly IBrush CodeBackground = Brush("#0f0f11");
    public static readonly IBrush Border = Brush("#2d2d32");
    public static readonly IBrush Separator = Brush("#27272a");
    public static readonly IBrush QuoteBar = Brush("#3f3f46");

    public static double HeadingFontSize(int level) => level switch
    {
        1 => 20,
        2 => 17.5,
        3 => 15.5,
        _ => BodyFontSize
    };

    private static ImmutableSolidColorBrush Brush(string color) => new(Color.Parse(color));
}
