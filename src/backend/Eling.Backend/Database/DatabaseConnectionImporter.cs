using Eling.Backend.Dtos;
using Eling.Core.Database;
using Microsoft.Extensions.Logging;

namespace Eling.Backend.Database;

public sealed class DatabaseConnectionImporter
{
    private readonly AppSettingsConnectionScanner _appSettingsConnectionScanner;
    private readonly IDatabaseConnectionStore _databaseConnectionStore;
    private readonly ILogger<DatabaseConnectionImporter>? _logger;

    public DatabaseConnectionImporter(
        AppSettingsConnectionScanner scanner,
        IDatabaseConnectionStore store,
        ILogger<DatabaseConnectionImporter>? logger = null)
    {
        _appSettingsConnectionScanner = scanner;
        _databaseConnectionStore = store;
        _logger = logger;
    }

    public async Task<IReadOnlyList<ImportResultDto>> ImportAsync(
        IReadOnlyList<string> settingsKeys,
        CancellationToken ct = default)
    {
        var results = new List<ImportResultDto>();
        var candidates = _appSettingsConnectionScanner.Scan();
        var existing = await _databaseConnectionStore.ListAsync(ct);
        var existingNames = new HashSet<string>(
            existing.Select(e => e.Name),
            StringComparer.OrdinalIgnoreCase);

        foreach (var key in settingsKeys)
        {
            var candidate = FindCandidate(candidates, key);

            if (candidate is null)
            {
                results.Add(new ImportResultDto(key, null, null, false, "not found in source"));
                continue;
            }

            if (candidate.Provider is null)
            {
                results.Add(new ImportResultDto(key, null, null, false, candidate.RejectionReason));
                continue;
            }

            var name = candidate.Provider == DatabaseProvider.Redis
                ? candidate.SettingsKey
                : candidate.Name;
            try
            {
                if (existingNames.Contains(name))
                {
                    results.Add(new ImportResultDto(key, null, name, false, "already exists"));
                    continue;
                }

                var conn = DatabaseConnection.Create(
                    name,
                    candidate.Provider.Value,
                    candidate.ConnectionString,
                    DatabaseEnvironment.Development,
                    allowAgentMutations: false,
                    requireApprovalForMutations: true,
                    readOnly: true);

                await _databaseConnectionStore.UpsertAsync(conn, ct);
                existingNames.Add(name);
                results.Add(new ImportResultDto(key, conn.Id, conn.Name, true, null));
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Import failed for key {Key}.", key);
                results.Add(new ImportResultDto(key, null, name, false, ex.Message));
            }
        }

        return results;
    }

    /// <summary>
    /// The candidate a handle names. The exact handle wins; a case-insensitive
    /// match is the fallback, because configuration keys are case-insensitive in
    /// ASP.NET Core and a user naming "default" means the same key as "Default".
    /// </summary>
    private static DetectedConnection? FindCandidate(
        IReadOnlyList<DetectedConnection> candidates,
        string key)
    {
        return candidates.FirstOrDefault(c =>
                   string.Equals(c.SettingsKey, key, StringComparison.Ordinal))
            ?? candidates.FirstOrDefault(c =>
                   string.Equals(c.SettingsKey, key, StringComparison.OrdinalIgnoreCase));
    }
}
