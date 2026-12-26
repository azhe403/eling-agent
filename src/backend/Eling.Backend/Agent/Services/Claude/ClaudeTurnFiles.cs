using System.Text;
using System.Text.Json;
using Eling.Backend.Endpoints;

namespace Eling.Backend.Agent.Services.Claude;

/// <summary>The files of one turn, in a folder only the user can open. Disposing it deletes them.</summary>
public sealed class ClaudeTurnFiles : IDisposable
{
    /// <summary>24 hours: the user may answer a question much later.</summary>
    public const int PermissionTimeoutMilliseconds = 24 * 60 * 60 * 1000;

    public const string ServerName = "eling";

    private readonly string _directory;
    private readonly FileStream _ownerLock;
    private readonly ILogger _logger;

    internal ClaudeTurnFiles(string directory, ILogger logger)
    {
        _directory = directory;
        _logger = logger;
        // Before the folder, so that no cleanup can ever see the folder without it.
        _ownerLock = Lock(directory);
        try
        {
            CreatePrivateDirectory(directory);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "The folder of a Claude Code turn could not be created");
            ReleaseLock();
            throw;
        }
    }

    /// <summary>Held by the backend that owns the folder, beside it.</summary>
    /// <exception cref="IOException">Another process holds it.</exception>
    internal static FileStream Lock(string directory)
    {
        var options = PrivateFile(FileMode.OpenOrCreate);
        options.Share = FileShare.None;
        return new FileStream(directory + ".lock", options);
    }

    private static void CreatePrivateDirectory(string directory)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The unique name of the turn, which its processes carry too.</summary>
    public string Name => Path.GetFileName(_directory);

    public string DirectoryPath => _directory;

    /// <summary>Written to a file, because the command line is visible to other users.</summary>
    public string WritePermissionConfig(Uri address, string secret)
    {
        var config = new
        {
            mcpServers = new Dictionary<string, object>
            {
                [ServerName] = new
                {
                    type = "http",
                    url = address.ToString(),
                    headers = new Dictionary<string, string> { ["Authorization"] = $"Bearer {secret}" },
                    timeout = PermissionTimeoutMilliseconds
                }
            }
        };
        return Write("mcp.json", JsonSerializer.Serialize(config));
    }

    public string WriteSystemPrompt(string text) => Write("system-prompt.md", text);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The files of a Claude Code turn could not be deleted; the next start tries again");
        }

        ReleaseLock();
    }

    private void ReleaseLock()
    {
        try
        {
            _ownerLock.Dispose();
            File.Delete(_ownerLock.Name);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The lock of a Claude Code turn could not be deleted");
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_directory, name);
        using var writer = new StreamWriter(path, new UTF8Encoding(false), PrivateFile(FileMode.CreateNew));
        writer.Write(content);
        return path;
    }

    private static FileStreamOptions PrivateFile(FileMode mode)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return options;
    }
}
