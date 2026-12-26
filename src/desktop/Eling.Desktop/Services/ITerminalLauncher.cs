using System.Threading.Tasks;

namespace Eling.Desktop.Services;

/// <summary>Opens the user's own terminal window. Nothing is read back from it.</summary>
public interface ITerminalLauncher
{
    /// <summary>Runs a script of <see cref="ClaudeSignInScript"/> in a new window. Returns null when it opened, or the reason it did not.</summary>
    Task<string?> StartAsync(string script);
}
