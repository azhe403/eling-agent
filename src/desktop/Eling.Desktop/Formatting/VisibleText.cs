using System.Globalization;
using System.Text;

namespace Eling.Desktop.Formatting;

/// <summary>
/// Makes characters visible that would otherwise hide or reorder text on screen, so
/// what the user approves reads the same as what runs.
/// </summary>
public static class VisibleText
{
    public static string Mark(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') continue;
            if (!Rune.TryGetRuneAt(text, i, out var rune))
            {
                AppendCode(result, text[i]);
                continue;
            }

            if (IsHidden(rune)) AppendCode(result, rune.Value);
            else result.Append(rune.ToString());
            i += rune.Utf16SequenceLength - 1;
        }

        return result.ToString();
    }

    private static void AppendCode(StringBuilder result, int value) =>
        result.Append("⟦U+").Append(value.ToString("X4", CultureInfo.InvariantCulture)).Append('⟧');

    private static bool IsHidden(Rune rune)
    {
        if (rune.Value is ' ' or '\n' or '\t') return false;

        // Letters and symbols that draw nothing: Hangul fillers and the blank Braille pattern.
        if (rune.Value is 0x115F or 0x1160 or 0x3164 or 0xFFA0 or 0x2800) return true;

        return Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control
            or UnicodeCategory.Format
            or UnicodeCategory.SpaceSeparator
            or UnicodeCategory.LineSeparator
            or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.PrivateUse
            or UnicodeCategory.OtherNotAssigned;
    }
}
