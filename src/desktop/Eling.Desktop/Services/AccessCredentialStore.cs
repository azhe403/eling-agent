using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Eling.Core.Scope;
using Eling.Core.Serialization;

namespace Eling.Desktop.Services;

/// <summary>
/// The Access service token of each remote instance, in one owner-only file beside
/// the desktop settings (mode 0600 on Linux and macOS), never in the settings file or a log.
/// </summary>
public sealed class AccessCredentialStore(string? directory = null)
{
    private const string FileName = "access-credentials.json";

    private readonly string _directory = directory ?? UserScope.Resolve(Environment.GetEnvironmentVariable("ELING_USER_SCOPE")).ConfigDirectory;
    private readonly object _gate = new();
    private Dictionary<string, AccessToken>? _tokens;

    public AccessToken? GetToken(string instanceId)
    {
        lock (_gate)
        {
            return Load().GetValueOrDefault(instanceId);
        }
    }

    public void SaveToken(string instanceId, AccessToken token)
    {
        lock (_gate)
        {
            var updated = new Dictionary<string, AccessToken>(Load(), StringComparer.Ordinal) { [instanceId] = token };
            Write(updated);
            _tokens = updated;
        }
    }

    public void RemoveToken(string instanceId)
    {
        lock (_gate)
        {
            var current = Load();
            if (!current.ContainsKey(instanceId))
            {
                return;
            }

            var updated = new Dictionary<string, AccessToken>(current, StringComparer.Ordinal);
            updated.Remove(instanceId);
            Write(updated);
            _tokens = updated;
        }
    }

    private Dictionary<string, AccessToken> Load()
    {
        if (_tokens is not null)
        {
            return _tokens;
        }

        var path = Path.Combine(_directory, FileName);
        var document = File.Exists(path)
            ? JsonSerializer.Deserialize<CredentialDocument>(File.ReadAllText(path), JsonDefaults.Shared)
            : null;
        _tokens = document?.Tokens is null
            ? new Dictionary<string, AccessToken>(StringComparer.Ordinal)
            : new Dictionary<string, AccessToken>(document.Tokens, StringComparer.Ordinal);
        return _tokens;
    }

    private void Write(Dictionary<string, AccessToken> tokens)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, FileName);
        var temp = path + ".tmp";
        File.Delete(temp);

        // The mode is set when the file is created, so the secret is never written to a wider file.
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using (var stream = new FileStream(temp, options))
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(JsonSerializer.Serialize(new CredentialDocument(tokens), JsonDefaults.Shared));
        }

        File.Move(temp, path, overwrite: true);
    }
}
