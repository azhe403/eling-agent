namespace Eling.Core.Database.Writes;

/// <summary>One lexical piece of a statement. Strings and identifiers keep their raw text.</summary>
public sealed record SqlToken(
    SqlTokenKind Kind,
    string Text,
    int Start)
{
    /// <summary>The index just past the token in the source text.</summary>
    public int End => Start + Text.Length;

    /// <summary>The bare name of a word or identifier, for keyword and table checks.</summary>
    public string Name => Kind switch
    {
        SqlTokenKind.QuotedIdentifier => Text.Length >= 2 ? Text[1..^1].Replace("\"\"", "\"").Replace("``", "`") : Text,
        _ => Text
    };
}
