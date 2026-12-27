using System.Text.RegularExpressions;
using Xunit;

namespace Eling.Backend.Tests;

/// <summary>
/// Enforces that private fields use descriptive domain names rather than generic
/// suffix names (e.g. _docsIndex instead of _index).
/// Uses pattern matching against the type's PascalCase name without hardcoded banned words.
/// </summary>
public sealed class FieldNamingConventionTests
{
    // Matches a private field declaration (static, readonly and volatile allowed; const, methods,
    // properties and expression-bodied members excluded). The type may hold spaces, nested generics
    // and array brackets.
    private static readonly Regex PrivateFieldRegex = new(
        @"^\s*private\s+(?!const\s)(?:(?:static|readonly|volatile)\s+)*(?<type>[A-Za-z_][A-Za-z0-9_.<>?,\[\] ]*?)\s+(?<name>_[A-Za-z0-9_]+)\s*(?:=(?!>).*)?;\s*$",
        RegexOptions.Compiled);

    private static readonly Regex PascalWordsRegex = new(
        @"[A-Z][a-z0-9]*",
        RegexOptions.Compiled);

    // BCL types of two or more PascalCase words whose first word would otherwise be required in the
    // field name (e.g. TimeSpan would demand "_time...", SemaphoreSlim would demand "_semaphore...").
    // Matched exactly against the base type name, after namespace, generic arguments, nullable and
    // array markers are stripped. Do not add entries to silence a violation; rename the field.
    private static readonly HashSet<string> IgnoredBclTypeNames = new(StringComparer.Ordinal)
    {
        "CancellationToken",
        "CancellationTokenSource",
        "ConcurrentDictionary",
        "ConcurrentQueue",
        "DateTime",
        "DateTimeOffset",
        "FileStream",
        "FileSystemWatcher",
        "HashSet",
        "HttpClient",
        "HttpContext",
        "IReadOnlyCollection",
        "IReadOnlyList",
        "MemoryStream",
        "RequestDelegate",
        "SemaphoreSlim",
        "StringBuilder",
        "StringComparison",
        "TimeSpan",
    };

    private static readonly HashSet<string> PlumbingFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "_lock",
        "_gate",
        "_syncRoot",
        "_cts",
        "_stopping",
        "_disposed",
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 12 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Eling.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repo root (Eling.slnx) not found from test output.");
    }

    private static string Relative(string repoRoot, string fullPath)
        => Path.GetRelativePath(repoRoot, fullPath).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>
    /// Reduces a field's declared type to its bare type name: drops nullable and array markers,
    /// generic arguments and any namespace qualifier (e.g. "System.Threading.SemaphoreSlim?" -> "SemaphoreSlim").
    /// </summary>
    public static string BaseTypeName(string rawType)
    {
        var name = rawType.Trim().TrimEnd('?');
        var genericIdx = name.IndexOf('<');
        if (genericIdx > 0) name = name[..genericIdx];
        name = name.Replace("[]", string.Empty).TrimEnd('?');
        var dotIdx = name.LastIndexOf('.');
        return dotIdx >= 0 ? name[(dotIdx + 1)..] : name;
    }

    public static string CleanTypeName(string rawType)
    {
        var name = BaseTypeName(rawType);

        // Strip interface prefix 'I' if followed by PascalCase (e.g. IDocsIndex -> DocsIndex)
        if (name.StartsWith('I') && name.Length > 2 && char.IsUpper(name[1]) && char.IsLower(name[2]))
            name = name[1..];

        return name;
    }

    [Fact]
    public void PrivateFields_MustIncludeDomainPartOfType()
    {
        var repoRoot = RepoRoot();
        var backendDir = Path.Combine(repoRoot, "src", "backend");
        var allBackendFiles = Directory.EnumerateFiles(backendDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

        var offenders = new List<string>();

        foreach (var file in allBackendFiles)
        {
            var rel = Relative(repoRoot, file);
            var lineNo = 0;
            foreach (var line in File.ReadLines(file))
            {
                lineNo++;
                var match = PrivateFieldRegex.Match(line);
                if (!match.Success) continue;

                var rawType = match.Groups["type"].Value;
                var fieldName = match.Groups["name"].Value;

                if (PlumbingFieldNames.Contains(fieldName)) continue;

                var baseType = BaseTypeName(rawType);
                if (IgnoredBclTypeNames.Contains(baseType)) continue;

                var cleanType = CleanTypeName(rawType);
                var words = PascalWordsRegex.Matches(cleanType).Select(m => m.Value).ToList();

                // If type has at least 2 words (e.g. Docs + Index, Docs + Service),
                // field name must contain the first (domain) word.
                if (words.Count >= 2)
                {
                    var domainWord = words[0];
                    if (!fieldName.Contains(domainWord, StringComparison.OrdinalIgnoreCase))
                    {
                        offenders.Add(
                            $"{rel}:{lineNo}: field '{fieldName}' of type '{rawType}' missing domain '{domainWord}' (expected e.g. '_{char.ToLowerInvariant(domainWord[0])}{domainWord[1..]}{words[^1]}')");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Field naming convention violated (new fields must include domain word from Type):\n" + string.Join("\n", offenders));
    }
}
