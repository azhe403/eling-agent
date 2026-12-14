using Eling.Core.Memory.Serialization;
using Eling.Core.Skill.Storage;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Eling.Core.Skill.Serialization;

/// <summary>
/// Reads and writes the canonical SKILL.md document:
/// <c>---\n{yaml}\n---\n{body}</c>. The body is stored verbatim; line-ending
/// normalization happens once on read (<c>\r\n</c> → <c>\n</c>). Any
/// frontmatter that violates the controlled vocabularies (scope / relation) or
/// the aggregate invariants is rejected with <see cref="SkillFrontMatterException"/>,
/// never coerced or dropped.
/// </summary>
/// <remarks>
/// No naming convention is registered: YamlDotNet applies
/// <c>UnderscoredNamingConvention</c> to the explicit <c>[YamlMember(Alias=…)]</c>
/// values as well (verified: <c>createdAt</c> serialized to <c>created_at</c>),
/// which would violate the spec's camelCase wire keys (§3.2). Every key is
/// pinned verbatim with camelCase aliases instead; <c>IgnoreUnmatchedProperties</c>
/// is kept on the deserializer as the brief requires.
/// </remarks>
internal static class SkillFileFormat
{
    private static readonly ISerializer Serializer = new SerializerBuilder()
        .WithTypeConverter(new LegacyTolerantDateTimeOffsetConverter())
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .IgnoreUnmatchedProperties()
        .WithTypeConverter(new LegacyTolerantDateTimeOffsetConverter())
        .Build();

    private const string Delimiter = "---";

    /// <summary>
    /// Validates a skill's cross-references ahead of any IO. Throws
    /// <see cref="SkillFrontMatterException"/> on vocabulary violations; the
    /// other aggregate invariants are enforced by the <see cref="Skill"/> constructor.
    /// </summary>
    public static void ValidateForWrite(Skill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);

        var index = 0;
        foreach (var reference in skill.RelatedMemories)
        {
            ValidateReference(reference, requireScope: true, $"relatedMemories[{index}]");
            index++;
        }

        index = 0;
        foreach (var reference in skill.RelatedSnippets)
        {
            ValidateReference(reference, requireScope: false, $"relatedSnippets[{index}]");
            index++;
        }
    }

    /// <summary>Serializes the skill to the full SKILL.md document text.</summary>
    public static string WriteDocument(Skill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        ValidateForWrite(skill);

        var frontMatter = new SkillFrontMatter
        {
            Id = skill.Id.Value,
            Name = skill.Name,
            Description = skill.Description,
            Tags = skill.Tags.Count > 0 ? [.. skill.Tags] : null,
            RelatedMemories = skill.RelatedMemories.Count > 0
                ? [.. skill.RelatedMemories.Select(r => new SkillRelatedMemoryFrontMatter
                    {
                        Id = r.Id,
                        Scope = r.Scope,
                        Relation = r.Relation,
                    })]
                : null,
            RelatedSnippets = skill.RelatedSnippets.Count > 0
                ? [.. skill.RelatedSnippets.Select(r => new SkillRelatedSnippetFrontMatter
                    {
                        Id = r.Id,
                        Relation = r.Relation,
                    })]
                : null,
            Source = skill.Source is null
                ? null
                : new SkillSourceFrontMatter { Upstream = skill.Source.Upstream, Tracked = skill.Source.Tracked },
            CreatedAt = skill.CreatedAt,
            UpdatedAt = skill.UpdatedAt,
        };

        // YamlDotNet emits Environment.NewLine on this platform; strip to LF so the
        // canonical document is identical on every OS.
        var yaml = Serializer.Serialize(frontMatter).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        return $"{Delimiter}\n{yaml}\n{Delimiter}\n{skill.Body}";
    }

    /// <summary>
    /// Serializes an EXTERNALLY-owned copy (an installed store skill): only
    /// name/description/tags/source - never the Eling-owned identity keys
    /// (id/createdAt/updatedAt), so a later scan keeps classifying it external.
    /// </summary>
    public static string WriteExternalDocument(Skill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);

        var frontMatter = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["name"] = skill.Name,
            ["description"] = skill.Description,
        };
        if (skill.Tags.Count > 0)
        {
            frontMatter["tags"] = skill.Tags.ToList();
        }

        if (skill.Source is not null)
        {
            frontMatter["source"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["upstream"] = skill.Source.Upstream,
                ["tracked"] = skill.Source.Tracked,
            };
        }

        var yaml = Serializer.Serialize(frontMatter).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        return $"{Delimiter}\n{yaml}\n{Delimiter}\n{skill.Body}";
    }

    /// <summary>
    /// Rewrites an externally-owned SKILL.md in place: description and tags are
    /// replaced, the body is replaced, and every other frontmatter key (name,
    /// license, metadata, ...) is preserved. The name is never touched - the
    /// file may sit in a folder whose name differs from the indexed name.
    /// </summary>
    public static string RewriteExternalDocument(
        string raw,
        string description,
        IReadOnlyCollection<string> tags,
        string body)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(body);

        var document = SplitDocument(raw);
        var frontMatter = DeserializeFrontMatterMap(document.Yaml);
        frontMatter["description"] = description;
        if (tags.Count > 0)
        {
            frontMatter["tags"] = tags.ToList();
        }
        else
        {
            frontMatter.Remove("tags");
        }

        var yaml = Serializer.Serialize(frontMatter).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        return $"{Delimiter}\n{yaml}\n{Delimiter}\n{body}";
    }

    /// <summary>
    /// Renames an externally-owned SKILL.md: only the frontmatter name is
    /// rewritten; every other key, and the body, is preserved.
    /// </summary>
    public static string RenameExternalDocument(string raw, string newName)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentException.ThrowIfNullOrWhiteSpace(newName);

        var document = SplitDocument(raw);
        var frontMatter = DeserializeFrontMatterMap(document.Yaml);
        frontMatter["name"] = newName;
        var yaml = Serializer.Serialize(frontMatter).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
        return $"{Delimiter}\n{yaml}\n{Delimiter}\n{document.Body}";
    }

    private static Dictionary<string, object?> DeserializeFrontMatterMap(string yaml)    {
        try
        {
            return Deserializer.Deserialize<Dictionary<string, object?>>(yaml)
                ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        }
        catch (YamlException ex)
        {
            throw new SkillFrontMatterException($"Frontmatter YAML is invalid: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Parses a SKILL.md document back into a <see cref="Skill"/>.
    /// <paramref name="expectedName"/> is the folder the document was read from;
    /// a frontmatter <c>name</c> that disagrees with it means the folder was
    /// renamed underneath the file (or vice versa) and is rejected rather than
    /// producing a skill whose identity lies about where it lives.
    /// </summary>
    /// <exception cref="SkillFrontMatterException">Anything unreadable, inconsistent or vocabulary-violating.</exception>
    public static Skill ParseSkill(string raw, string expectedName)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedName);

        var document = SplitDocument(raw);
        var frontMatter = DeserializeFrontMatter(document.Yaml);

        if (frontMatter is null)
        {
            throw new SkillFrontMatterException("Frontmatter block is empty.");
        }

        if (!SkillId.TryParse(frontMatter.Id, out var id))
        {
            throw new SkillFrontMatterException($"Frontmatter 'id' value '{frontMatter.Id}' is not a ULID.");
        }

        var name = ValidateFrontMatterName(frontMatter.Name, expectedName);

        if (frontMatter.CreatedAt == default)
        {
            throw new SkillFrontMatterException("Frontmatter 'createdAt' is missing or unparsable.");
        }

        var updatedAt = frontMatter.UpdatedAt == default ? frontMatter.CreatedAt : frontMatter.UpdatedAt;

        var references = ParseReferencesAndSource(frontMatter);

        try
        {
            return new Skill(
                name,
                frontMatter.Description,
                document.Body,
                frontMatter.Tags,
                references.RelatedMemories,
                references.RelatedSnippets,
                references.Source,
                id,
                SkillOrigin.Eling,
                frontMatter.CreatedAt,
                updatedAt);
        }
        catch (ArgumentException ex)
        {
            throw new SkillFrontMatterException($"Frontmatter violates the skill invariants: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Tolerant read of a SKILL.md that is about to be ADOPTED: the same YAML
    /// frontmatter reader as <see cref="ParseSkill"/>, but the Eling-owned keys
    /// that adoption rewrites anyway (<c>id</c>, <c>createdAt</c>,
    /// <c>updatedAt</c>) are not required — an externally-supplied file is not
    /// expected to carry them. Everything else is validated with the same
    /// rules the strict reader applies: the YAML must parse, the optional
    /// <c>name</c> must be valid and agree with <paramref name="expectedName"/>
    /// (absent means the folder name is written in), and the
    /// <c>description</c> must be non-empty and within the aggregate limit.
    /// The body is returned verbatim (line-ending normalized once, as everywhere
    /// else in the pipeline).
    /// </summary>
    /// <exception cref="SkillFrontMatterException">Anything unreadable, inconsistent or vocabulary-violating.</exception>
    public static AdoptionRead ParseForAdoption(string raw, string expectedName, bool truncateDescription = false)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedName);

        var document = SplitDocument(raw);
        var frontMatter = DeserializeFrontMatter(document.Yaml);

        if (frontMatter is null)
        {
            throw new SkillFrontMatterException("Frontmatter block is empty.");
        }

        // An absent name is an "added" key (the folder defines identity); a
        // present-but-invalid or mismatched value is a hard refusal.
        var name = string.IsNullOrWhiteSpace(frontMatter.Name)
            ? expectedName
            : ValidateFrontMatterName(frontMatter.Name, expectedName);

        if (string.IsNullOrWhiteSpace(frontMatter.Description))
        {
            throw new SkillFrontMatterException("Frontmatter 'description' is missing or empty.");
        }

        var description = frontMatter.Description;
        if (description.Length > Skill.MaxDescriptionLength)
        {
            if (!truncateDescription)
            {
                throw new SkillFrontMatterException(
                    $"Frontmatter 'description' is {description.Length} characters; the maximum is {Skill.MaxDescriptionLength}.");
            }

            // A foreign SKILL.md can carry a long description; the copy is an
            // externally-owned install, so it is cut to Eling's limit instead
            // of being refused outright.
            description = string.Concat(
                description.AsSpan(0, Skill.MaxDescriptionLength - 3).TrimEnd(), "...");
        }

        if (string.IsNullOrWhiteSpace(document.Body))
        {
            throw new SkillFrontMatterException("SKILL.md has no body; Eling requires a non-empty body to adopt it.");
        }

        var references = ParseReferencesAndSource(frontMatter);

        return new AdoptionRead(
            name,
            description,
            document.Body,
            frontMatter.Tags,
            references.RelatedMemories,
            references.RelatedSnippets,
            references.Source);
    }

    private sealed record SkillDocument(
        string Yaml,
        string Body);

    private sealed record ReferencesAndSource(
        List<RelatedReference> RelatedMemories,
        List<RelatedReference> RelatedSnippets,
        SkillSource? Source);

    private static SkillDocument SplitDocument(string raw)
    {
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        if (!normalized.StartsWith($"{Delimiter}\n", StringComparison.Ordinal))
        {
            throw new SkillFrontMatterException("Not a SKILL.md document: missing leading '---' delimiter.");
        }

        var yamlStart = Delimiter.Length + 1;
        var closing = normalized.IndexOf($"\n{Delimiter}\n", yamlStart, StringComparison.Ordinal);
        string yaml;
        string body;

        if (closing >= 0)
        {
            yaml = normalized.Substring(yamlStart, closing - yamlStart);
            body = normalized.Substring(closing + 1 + Delimiter.Length + 1);
        }
        else if (normalized.EndsWith($"\n{Delimiter}", StringComparison.Ordinal))
        {
            yaml = normalized.Substring(yamlStart, normalized.Length - ($"\n{Delimiter}".Length) - yamlStart);
            body = string.Empty;
        }
        else
        {
            throw new SkillFrontMatterException("Not a SKILL.md document: missing closing '---' delimiter.");
        }

        return new SkillDocument(yaml, body);
    }

    private static SkillFrontMatter? DeserializeFrontMatter(string yaml)
    {
        try
        {
            return Deserializer.Deserialize<SkillFrontMatter>(yaml);
        }
        catch (Exception ex) when (ex is not SkillFrontMatterException)
        {
            throw new SkillFrontMatterException($"Invalid YAML frontmatter: {ex.Message}", ex);
        }
    }

    private static string ValidateFrontMatterName(string? name, string expectedName)
    {
        if (!Skill.ValidateName(name))
        {
            throw new SkillFrontMatterException(
                $"Frontmatter 'name' value '{name}' is not a valid kebab-case skill name.");
        }

        if (!string.Equals(name, expectedName, StringComparison.Ordinal))
        {
            throw new SkillFrontMatterException(
                $"Frontmatter name '{name}' does not match folder name '{expectedName}'; the folder and the file have drifted apart.");
        }

        return name!;
    }

    private static ReferencesAndSource ParseReferencesAndSource(SkillFrontMatter frontMatter)
    {
        var relatedMemories = new List<RelatedReference>();
        var index = 0;
        foreach (var item in frontMatter.RelatedMemories ?? [])
        {
            var where = $"relatedMemories[{index}]";
            if (!SkillVocabulary.IsMemoryScope(item.Scope))
            {
                throw new SkillFrontMatterException(
                    $"{where}: scope '{item.Scope}' is not one of {string.Join(", ", SkillVocabulary.MemoryScopes)} (a scope is required on memory references).");
            }

            relatedMemories.Add(ToReference(item.Id, item.Scope, item.Relation, where, requireScope: true));
            index++;
        }

        var relatedSnippets = new List<RelatedReference>();
        index = 0;
        foreach (var item in frontMatter.RelatedSnippets ?? [])
        {
            var where = $"relatedSnippets[{index}]";
            if (item.Scope is not null)
            {
                throw new SkillFrontMatterException(
                    $"{where}: related snippets must not carry a scope (found '{item.Scope}').");
            }

            relatedSnippets.Add(ToReference(item.Id, null, item.Relation, where, requireScope: false));
            index++;
        }

        SkillSource? source = frontMatter.Source is null
            ? null
            : new SkillSource(frontMatter.Source.Upstream, frontMatter.Source.Tracked);

        return new ReferencesAndSource(relatedMemories, relatedSnippets, source);
    }

    private static RelatedReference ToReference(string? id, string? scope, string? relation, string where, bool requireScope)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new SkillFrontMatterException($"{where}: 'id' is missing.");
        }

        if (string.IsNullOrWhiteSpace(relation))
        {
            throw new SkillFrontMatterException($"{where}: 'relation' is missing.");
        }

        if (!SkillVocabulary.IsRelation(relation))
        {
            throw new SkillFrontMatterException(
                $"{where}: relation '{relation}' is not one of {string.Join(", ", SkillVocabulary.Relations)}.");
        }

        try
        {
            return new RelatedReference(id, requireScope ? scope : null, relation);
        }
        catch (ArgumentException ex)
        {
            throw new SkillFrontMatterException($"{where}: {ex.Message}", ex);
        }
    }

    private static void ValidateReference(RelatedReference reference, bool requireScope, string where)
    {
        if (requireScope && !SkillVocabulary.IsMemoryScope(reference.Scope))
        {
            throw new SkillFrontMatterException(
                $"{where}: scope '{reference.Scope}' is not one of {string.Join(", ", SkillVocabulary.MemoryScopes)} (a scope is required on memory references).");
        }

        // Snippet references must omit the scope entirely — even an explicit
        // null round-trips through the aggregate fine, so only the value is rejected.
        if (!requireScope && reference.Scope is not null)
        {
            throw new SkillFrontMatterException(
                $"{where}: related snippets must not carry a scope (found '{reference.Scope}').");
        }

        if (!SkillVocabulary.IsRelation(reference.Relation))
        {
            throw new SkillFrontMatterException(
                $"{where}: relation '{reference.Relation}' is not one of {string.Join(", ", SkillVocabulary.Relations)}.");
        }
    }
}