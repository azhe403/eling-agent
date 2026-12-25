namespace Eling.Core.Memory;

/// <summary>Cuts text without leaving half of a surrogate pair at the end.</summary>
public static class TextCut
{
    public static string Head(string text, int length)
    {
        if (text.Length <= length) return text;
        return text[..(length > 0 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length)];
    }
}
