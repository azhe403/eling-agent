using System.Globalization;
using System.Text.RegularExpressions;

namespace Eling.Desktop.Formatting;

/// <summary>Short token counts: "640", "3.9k", "200k", "1M".</summary>
public static partial class TokenText
{
    public static string Format(long tokens) => tokens switch
    {
        < 1_000 => tokens.ToString(CultureInfo.InvariantCulture),
        < 9_950 => (tokens / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        < 999_500 => (tokens / 1_000d).ToString("0", CultureInfo.InvariantCulture) + "k",
        _ => (tokens / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M"
    };

    /// <summary>Without rounding, so that the text can be edited and read back: "200k", "1M", "131072".</summary>
    public static string FormatExact(long tokens) => tokens switch
    {
        > 0 when tokens % 1_000_000 == 0 => (tokens / 1_000_000).ToString(CultureInfo.InvariantCulture) + "M",
        > 0 when tokens % 1_000 == 0 => (tokens / 1_000).ToString(CultureInfo.InvariantCulture) + "k",
        _ => tokens.ToString(CultureInfo.InvariantCulture)
    };

    /// <summary>Reads "200k", "1.5M", "131072" and "131,072" or "131.072"; null for anything else.</summary>
    public static long? Parse(string text)
    {
        var match = SizePattern().Match(text.Trim());
        if (!match.Success) return null;
        var unit = match.Groups["unit"].Value.ToUpperInvariant();
        var number = match.Groups["number"].Value;
        // Without a unit a separator can only group thousands, because there are no parts of a token.
        if (unit.Length == 0) number = GroupedPattern().IsMatch(number) ? number.Replace(",", "").Replace(".", "") : number;
        else number = number.Replace(',', '.');
        if (!decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
        var tokens = value * (unit == "M" ? 1_000_000 : unit == "K" ? 1_000 : 1);
        return tokens == decimal.Truncate(tokens) ? (long)tokens : null;
    }

    [GeneratedRegex(@"^(?<number>[0-9][0-9.,]{0,14})\s*(?<unit>[kKmM]?)$")]
    private static partial Regex SizePattern();

    [GeneratedRegex(@"^[0-9]{1,3}(,[0-9]{3})+$|^[0-9]{1,3}(\.[0-9]{3})+$")]
    private static partial Regex GroupedPattern();

    /// <summary>How full a context is, or only the part that is known; empty when nothing is.</summary>
    public static string FormatContext(long? used, long? max, bool isMaxEstimated = false)
    {
        var about = isMaxEstimated ? "~" : "";
        return (used, max) switch
        {
            ({ } some, { } all) => $"Context {Format(some)} / {about}{Format(all)} ({about}{(100d * some / all).ToString("0.#", CultureInfo.InvariantCulture)}%)",
            ({ } some, null) => $"Context {Format(some)}",
            (null, { } all) => $"Context size {about}{Format(all)}",
            _ => ""
        };
    }
}
