using System.Text;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>
/// Splits output into lines without ever holding more than <paramref name="maxLength"/> characters. A
/// longer line is dropped as a whole, because half of a JSON message says nothing.
/// </summary>
public sealed class ClaudeLineReader(int maxLength, ILogger logger)
{
    /// <summary>One message can hold a whole file, but not much more.</summary>
    public const int DefaultMaxLength = 8 * 1024 * 1024;

    public async Task ReadAsync(Stream output, Func<string, Task> onLine, CancellationToken ct)
    {
        using var reader = new StreamReader(output, new UTF8Encoding(false), false, 16 * 1024, leaveOpen: true);
        var buffer = new char[16 * 1024];
        var line = new StringBuilder();
        long length = 0;
        while (await reader.ReadAsync(buffer, ct) is var count and > 0)
        {
            var start = 0;
            while (start < count)
            {
                var end = Array.IndexOf(buffer, '\n', start, count - start);
                var part = (end < 0 ? count : end) - start;
                length += part;
                if (length <= maxLength)
                {
                    line.Append(buffer, start, part);
                }
                else
                {
                    line.Clear();
                }

                start += part + 1;
                if (end >= 0)
                {
                    await FinishAsync();
                }
            }
        }

        await FinishAsync();

        async Task FinishAsync()
        {
            if (length > maxLength)
            {
                logger.LogWarning("Claude Code wrote a line of {Length} characters, which is over the limit and ignored", length);
            }
            else if (length > 0)
            {
                await onLine(line.ToString());
            }

            line.Clear();
            length = 0;
        }
    }
}
