using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Eling.Core.Memory.Serialization;

/// <summary>
/// The one Markdown representation of a memory: YAML front matter plus the
/// content body. Shared by the live storage and the data backup, so an exported
/// memory file is exactly what the store would have written and can be read
/// back by either side.
/// </summary>
public static class MemoryMarkdown
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .WithTypeConverter(new LegacyTolerantDateTimeOffsetConverter())
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .WithTypeConverter(new LegacyTolerantDateTimeOffsetConverter())
        .Build();

    /// <summary>Front matter followed by the raw content, no trailing rewrite.</summary>
    public static string Write(Memory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);

        var frontMatter = new MemoryFrontMatter
        {
            Id = memory.Id.Value,
            Type = memory.Type.ToString().ToLowerInvariant(),
            Status = memory.Status.ToString().ToLowerInvariant(),
            Tags = memory.Tags.Count > 0 ? memory.Tags.ToList() : null,
            CreatedAt = memory.CreatedAt,
            UpdatedAt = memory.UpdatedAt,
            Source = memory.Source,
        };

        var yaml = Serializer.Serialize(frontMatter).TrimEnd();
        return $"---\n{yaml}\n---\n{memory.Content}";
    }

    /// <summary>
    /// Parses one stored memory file. Throws <see cref="InvalidDataException"/>
    /// for a file that is not a memory, so a caller deciding to skip a bad file
    /// can do so per file instead of losing the whole listing.
    /// </summary>
    public static Memory Parse(string rawMarkdown)
    {
        if (string.IsNullOrWhiteSpace(rawMarkdown))
        {
            throw new InvalidDataException("Memory Markdown file is empty.");
        }

        var lines = rawMarkdown.Replace("\r\n", "\n").Split('\n');

        if (lines.Length < 3 || lines[0].Trim() != "---")
        {
            throw new InvalidDataException("Malformed Memory Markdown: Missing valid YAML front matter delimiters.");
        }

        var closingDelimiterIndex = -1;
        for (var i = 1; i < lines.Length; i++)
        {
            if (lines[i].Trim() == "---")
            {
                closingDelimiterIndex = i;
                break;
            }
        }

        if (closingDelimiterIndex <= 1)
        {
            throw new InvalidDataException("Malformed Memory Markdown: Missing valid YAML front matter delimiters.");
        }

        var yamlBlock = string.Join("\n", lines.Skip(1).Take(closingDelimiterIndex - 1));
        var content = string.Join("\n", lines.Skip(closingDelimiterIndex + 1)).TrimStart('\r', '\n');

        MemoryFrontMatter frontMatter;
        try
        {
            frontMatter = Deserializer.Deserialize<MemoryFrontMatter>(yamlBlock);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException("Malformed YAML front matter.", ex);
        }

        if (frontMatter == null || string.IsNullOrWhiteSpace(frontMatter.Id))
        {
            throw new InvalidDataException("Malformed Memory: Missing Id in front matter.");
        }

        if (!Enum.TryParse<MemoryType>(frontMatter.Type, true, out var memoryType))
        {
            throw new InvalidDataException($"Unknown MemoryType: '{frontMatter.Type}'.");
        }

        if (!Enum.TryParse<MemoryStatus>(frontMatter.Status, true, out var memoryStatus))
        {
            throw new InvalidDataException($"Unknown MemoryStatus: '{frontMatter.Status}'.");
        }

        return new Memory(
            type: memoryType,
            content: content,
            tags: frontMatter.Tags,
            source: frontMatter.Source,
            status: memoryStatus,
            id: MemoryId.Parse(frontMatter.Id),
            createdAt: frontMatter.CreatedAt,
            updatedAt: frontMatter.UpdatedAt);
    }
}
