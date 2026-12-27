using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Eling.Desktop.Services;

/// <summary>
/// Tells the Linux desktop which application the window belongs to. Without an entry the dock shows
/// a nameless icon and offers no pin. There is no installer for Linux yet, so the app keeps its own
/// entry in the user's data folder, pointing to the program that was started last.
/// </summary>
public sealed class LinuxDesktopEntry(string dataDirectory, ILogger logger)
{
    /// <summary>The window class; the entry has to have the same name.</summary>
    public const string AppId = "eling-desktop";

    /// <summary>Marks an entry as written here. One without it is the user's own and stays.</summary>
    private const string OwnMark = "X-Eling-Managed=true";

    /// <summary>Settings of a development run that the program needs again when the dock starts it.</summary>
    private static readonly string[] KeptVariables = ["DOTNET_ROOT", "ELING_USER_SCOPE"];

    private string EntryPath => Path.Combine(dataDirectory, "applications", $"{AppId}.desktop");

    private string IconPath => Path.Combine(dataDirectory, "icons", "hicolor", "512x512", "apps", $"{AppId}.png");

    public void Register(IReadOnlyList<string> command, Func<string, string?> readVariable, Func<Stream> openIcon)
    {
        try
        {
            if (File.Exists(EntryPath) && !File.ReadAllText(EntryPath).Contains(OwnMark, StringComparison.Ordinal)) return;

            if (!File.Exists(IconPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(IconPath)!);
                using var icon = openIcon();
                using var file = File.Create(IconPath);
                icon.CopyTo(file);
            }

            var variables = KeptVariables
                .Select(name => $"{name}={readVariable(name)}")
                .Where(pair => !pair.EndsWith('='))
                .ToList();
            var entry = Compose(variables.Count == 0 ? command : ["env", .. variables, .. command]);
            if (File.Exists(EntryPath) && File.ReadAllText(EntryPath) == entry) return;
            Directory.CreateDirectory(Path.GetDirectoryName(EntryPath)!);
            File.WriteAllText(EntryPath, entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not register the app with the Linux desktop");
        }
    }

    private string Compose(IEnumerable<string> command) =>
        $"""
        [Desktop Entry]
        Type=Application
        Name=Eling
        Comment=Agentic chat, memories and tools of Eling
        Exec={string.Join(' ', command.Select(Quote))}
        Icon={IconPath}
        Terminal=false
        Categories=Development;
        StartupWMClass={AppId}
        {OwnMark}

        """;

    /// <summary>One argument of an Exec line. The file format unescapes a backslash once more before the quotes are read.</summary>
    private static string Quote(string argument)
    {
        var quoted = new StringBuilder("\"");
        foreach (var character in argument)
        {
            quoted.Append(character switch
            {
                '\\' => @"\\\\",
                '"' or '`' or '$' => $@"\\{character}",
                '%' => "%%",
                _ => character.ToString()
            });
        }

        return quoted.Append('"').ToString();
    }
}
