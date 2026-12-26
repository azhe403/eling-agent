using System.Collections.Generic;
using System.Linq;

namespace Eling.Desktop.Services;

/// <summary>The terminal programs Eling knows, in the order they are tried, with what each expects before a command.</summary>
public static class LinuxTerminals
{
    private sealed record Terminal(
        string Name,
        params string[] BeforeCommand);

    private static readonly Terminal[] Known =
    [
        // The user's own choice of terminal, then the system's.
        new("xdg-terminal-exec"),
        new("x-terminal-emulator", "-e"),
        new("ptyxis", "--"),
        new("gnome-terminal", "--"),
        new("konsole", "-e"),
        new("xfce4-terminal", "-x"),
        new("kitty"),
        new("alacritty", "-e"),
        new("foot"),
        new("xterm", "-e")
    ];

    public static IEnumerable<string> Names => Known.Select(terminal => terminal.Name);

    /// <summary>The arguments that run a command, given as separate arguments, in a new window.</summary>
    public static IReadOnlyList<string> ArgumentsFor(string name, params string[] command) =>
        [.. Known.First(terminal => terminal.Name == name).BeforeCommand, .. command];
}
