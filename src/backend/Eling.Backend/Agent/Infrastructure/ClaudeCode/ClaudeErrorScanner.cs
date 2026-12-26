using System.Text;

namespace Eling.Backend.Agent.Infrastructure.ClaudeCode;

/// <summary>
/// Reads the error output without keeping it: it can name the user's account. Only its length and
/// whether <paramref name="text"/> is in its first part are known afterwards.
/// </summary>
public sealed class ClaudeErrorScanner(string text, int maxScan)
{
    public long Length { get; private set; }

    public bool IsFound { get; private set; }

    public async Task ReadAsync(Stream output, CancellationToken ct)
    {
        using var reader = new StreamReader(output, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var buffer = new char[4096];
        var end = string.Empty;
        while (await reader.ReadAsync(buffer, ct) is var count and > 0)
        {
            Length += count;
            if (!IsFound && Length <= maxScan)
            {
                // The text can be split between two reads.
                var window = end + new string(buffer, 0, count);
                IsFound = window.Contains(text, StringComparison.OrdinalIgnoreCase);
                end = window[Math.Max(0, window.Length - text.Length)..];
            }
        }
    }
}
