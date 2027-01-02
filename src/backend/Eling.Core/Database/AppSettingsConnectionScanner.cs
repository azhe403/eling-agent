using Eling.Core.Database.Mongo;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Npgsql;
using StackExchange.Redis;

namespace Eling.Core.Database;

public sealed class AppSettingsConnectionScanner
{
    private const string BaseFileName = "appsettings.json";

    private readonly string _filePath;
    private readonly ILogger<AppSettingsConnectionScanner>? _logger;

    public AppSettingsConnectionScanner(
        string filePath,
        ILogger<AppSettingsConnectionScanner>? logger = null)
    {
        _filePath = filePath;
        _logger = logger;
    }

    public IReadOnlyList<DetectedConnection> Scan()
    {
        var results = new List<DetectedConnection>();
        var handles = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in ResolveFiles())
        {
            foreach (var candidate in ScanFile(file))
            {
                results.Add(WithHandle(candidate, file, handles));
            }
        }

        return results;
    }

    private IEnumerable<string> ResolveFiles()
    {
        if (Directory.Exists(_filePath))
        {
            // Scan every appsettings*.json in the directory (appsettings.json,
            // appsettings.Development.json, appsettings.Staging.json, ...).
            return OrderFiles(Directory.EnumerateFiles(_filePath, AppSettingsSourceResolver.FilePattern));
        }

        if (File.Exists(_filePath))
        {
            return new[] { _filePath };
        }

        return Array.Empty<string>();
    }

    /// <summary>
    /// The base file first, then the environment files in a stable order, so the
    /// list a user reads starts with the configuration that is always present.
    /// </summary>
    private static IReadOnlyList<string> OrderFiles(IEnumerable<string> files)
    {
        return files
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .OrderBy(f => IsBaseFile(Path.GetFileName(f)) ? 0 : 1)
            .ToList();
    }

    /// <summary>
    /// Gives the candidate the handle the importer matches on and the file it
    /// came from. The handle is unique per file and key, so the same key in two
    /// appsettings files stays two candidates a user can tell apart.
    /// </summary>
    private static DetectedConnection WithHandle(
        DetectedConnection candidate,
        string filePath,
        ISet<string> taken)
    {
        var fileName = Path.GetFileName(filePath);
        return candidate with
        {
            SettingsKey = BuildHandle(fileName, candidate.SettingsKey, taken),
            SourceFile = fileName
        };
    }

    /// <summary>
    /// The base file keeps the key as written ("Default"); an environment file
    /// qualifies it with the environment name ("Staging:Default") so the same
    /// key in two files never collapses into one candidate. A handle that is
    /// already taken falls back to the file name, which is unique per file.
    /// </summary>
    private static string BuildHandle(string fileName, string key, ISet<string> taken)
    {
        var handle = IsBaseFile(fileName) ? key : $"{EnvironmentName(fileName)}:{key}";
        if (taken.Add(handle))
        {
            return handle;
        }

        handle = $"{fileName}:{key}";
        if (taken.Add(handle))
        {
            return handle;
        }

        var suffix = 2;
        while (!taken.Add($"{handle}#{suffix}"))
        {
            suffix++;
        }

        return $"{handle}#{suffix}";
    }

    private static bool IsBaseFile(string fileName)
        => string.Equals(fileName, BaseFileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The environment name a file carries: everything between "appsettings." and
    /// ".json" (appsettings.Staging.json gives Staging). A file that does not
    /// follow the convention contributes its own name, so its handle still says
    /// where it came from.
    /// </summary>
    private static string EnvironmentName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        const string prefix = "appsettings.";
        return stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? stem[prefix.Length..]
            : stem;
    }

    private IReadOnlyList<DetectedConnection> ScanFile(string filePath)
    {
        var results = new List<DetectedConnection>();

        JsonDocument doc;
        try
        {
            var json = File.ReadAllText(filePath);
            doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to parse appsettings at {Path}.", filePath);
            return results;
        }

        using (doc)
        {
            // Standard ASP.NET Core section: { "ConnectionStrings": { "Key": "conn str" } }
            if (doc.RootElement.TryGetProperty("ConnectionStrings", out var cs) &&
                cs.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in cs.EnumerateObject())
                {
                    // Skip duplicates already found in this same file.
                    if (results.Any(r => string.Equals(r.SettingsKey, prop.Name, StringComparison.Ordinal)))
                    {
                        continue;
                    }
                    AddCandidate(results, prop.Name, prop.Value);
                }
            }

            // Nested connection-string objects at any depth.
            ScanNested(doc.RootElement, results, string.Empty);
        }

        return results;
    }

    private void ScanNested(JsonElement element, List<DetectedConnection> results, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        // If this object directly carries a ConnectionString, treat it as a candidate.
        if (TryGetCaseInsensitive(element, "ConnectionString", out var csProp) &&
            csProp.ValueKind == JsonValueKind.String)
        {
            var key = string.IsNullOrWhiteSpace(path) ? "ConnectionString" : path;
            var connectionString = csProp.GetString() ?? string.Empty;
            if (TryGetCaseInsensitive(element, "Password", out var passwordProp) &&
                passwordProp.ValueKind == JsonValueKind.String)
            {
                connectionString = WithRedisPassword(connectionString, passwordProp.GetString() ?? string.Empty);
            }

            // Avoid duplicates already added by the standard ConnectionStrings section.
            if (!results.Any(r => string.Equals(r.SettingsKey, key, StringComparison.Ordinal)))
            {
                results.Add(Classify(key, connectionString));
            }
        }

        foreach (var prop in element.EnumerateObject())
        {
            if (string.Equals(prop.Name, "ConnectionStrings", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(prop.Name, "ConnectionString", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var childPath = string.IsNullOrWhiteSpace(path)
                ? prop.Name
                : path + "." + prop.Name;

            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                ScanNested(prop.Value, results, childPath);
            }
            else if (prop.Value.ValueKind == JsonValueKind.Array)
            {
                var idx = 0;
                foreach (var item in prop.Value.EnumerateArray())
                {
                    ScanNested(item, results, childPath + "[" + idx + "]");
                    idx++;
                }
            }
        }
    }

    private void AddCandidate(List<DetectedConnection> results, string key, JsonElement valueElement)
    {
        if (valueElement.ValueKind != JsonValueKind.String)
        {
            results.Add(new DetectedConnection(
                key,
                key,
                string.Empty,
                "***",
                null,
                "value is not a string"));
            return;
        }

        var value = valueElement.GetString() ?? string.Empty;
        results.Add(Classify(key, value));
    }

    private DetectedConnection Classify(string key, string value)
    {
        DatabaseProvider? provider = null;
        string? rejection = null;
        string name = key;
        string masked = "***";
        bool classified = false;

        // The scheme settles it before any key=value builder votes: Redis would
        // otherwise read a MongoDB URL as an endpoint list.
        if (MongoConnectionUrl.HasScheme(value))
        {
            return ClassifyMongoDb(key, value);
        }

        // Raw-key pre-scan: the MySQL and Npgsql builders both accept Host=
        // (MySQL aliases it to Server=), so the split has to happen before
        // either builder votes. Server= wins for MySQL; Host= wins for
        // PostgreSQL; mixed strings resolve to MySQL.
        var hasServer = value.Contains("Server=", StringComparison.OrdinalIgnoreCase);
        var hasHost = value.Contains("Host=", StringComparison.OrdinalIgnoreCase);

        if (!hasServer && hasHost)
        {
            var pg = TryClassifyPostgreSql(key, value);
            if (pg is not null) return pg;
        }

        try
        {
            var mb = new MySqlConnectionStringBuilder(value);
            if (!string.IsNullOrWhiteSpace(mb.Server) && !string.IsNullOrWhiteSpace(mb.Database))
            {
                provider = DatabaseProvider.MySql;
                name = mb.Port != 3306
                    ? $"{mb.Database}@{mb.Server}:{mb.Port}"
                    : $"{mb.Database}@{mb.Server}";
                var mBuilder = new MySqlConnectionStringBuilder(value) { Password = "***" };
                masked = mBuilder.ToString();
                classified = true;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "Connection string for key {Key} could not be parsed as MySQL", key);
        }

        if (!classified)
        {
            try
            {
                var sb = new SqliteConnectionStringBuilder(value);
                if (!string.IsNullOrWhiteSpace(sb.DataSource))
                {
                    provider = DatabaseProvider.Sqlite;
                    var ds = sb.DataSource;
                    if (ds.Equals(":memory:", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(ds))
                    {
                        name = key;
                    }
                    else
                    {
                        name = $"{Path.GetFileNameWithoutExtension(ds)}@local";
                    }
                    var sBuilder = new SqliteConnectionStringBuilder(value);
                    masked = sBuilder.ToString();
                    classified = true;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Connection string for key {Key} could not be parsed as SQLite", key);
            }
        }

        if (!classified)
        {
            try
            {
                var options = ConfigurationOptions.Parse(value);
                if (options.EndPoints.Count > 0)
                {
                    provider = DatabaseProvider.Redis;
                    // The host is read through the connection-string factory, so
                    // the scanner and the dashboard form cannot disagree about
                    // what a stored endpoint means.
                    var host = DatabaseConnectionStringFactory.GetRedisHost(options) ?? key;
                    name = host.Contains("redis", StringComparison.OrdinalIgnoreCase)
                        ? host
                        : $"redis-{host}";
                    var maskedOptions = ConfigurationOptions.Parse(value);
                    maskedOptions.Password = "*****";
                    masked = maskedOptions.ToString();
                    classified = true;
                }
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Connection string for key {Key} could not be parsed as Redis options", key);
            }
        }

        if (!classified && !hasServer && !hasHost && HasNpgsqlOnlyKeyword(value))
        {
            // Exotic keying without Host= or Server=: the Npgsql-only keyword
            // is the tell. With none of those, the MySQL attempt above stands.
            var pg = TryClassifyPostgreSql(key, value);
            if (pg is not null)
            {
                return pg;
            }
        }

        if (!classified)
        {
            provider = null;
            rejection = "unrecognized connection string";
            name = key;
            masked = "***";
        }

        return new DetectedConnection(key, name, value, masked, provider, rejection);
    }

    /// <summary>
    /// A Postgres string in the shape the import convention requires: a host
    /// and a database. Host-only values are deliberately not importable —
    /// the naming convention derives from the database. Null when the value
    /// does not parse or lacks either field.
    /// </summary>
    private static DetectedConnection? TryClassifyPostgreSql(string key, string value)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(value);
            if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Database))
            {
                return null;
            }

            var name = builder.Port != 5432
                ? $"{builder.Database}@{builder.Host}:{builder.Port}"
                : $"{builder.Database}@{builder.Host}";
            var maskedBuilder = new NpgsqlConnectionStringBuilder(value) { Password = "***" };
            return new DetectedConnection(key, name, value, maskedBuilder.ToString(), DatabaseProvider.PostgreSql, null);
        }
        catch
        {
            return null;
        }
    }

    private static DetectedConnection ClassifyMongoDb(string key, string value)
    {
        var url = MongoConnectionUrl.TryParse(value);
        if (url is null)
        {
            return new DetectedConnection(key, key, value, "***", null, "unrecognized connection string");
        }

        var host = url.Port == MongoConnectionUrl.DefaultPort ? url.Host : $"{url.Host}:{url.Port}";
        var name = url.Database is null ? host : $"{url.Database}@{host}";
        return new DetectedConnection(key, name, value, url.ToMaskedString(), DatabaseProvider.MongoDb, null);
    }

    private static bool HasNpgsqlOnlyKeyword(string value) =>
        value.Contains("SSL Mode=", StringComparison.OrdinalIgnoreCase)
        || value.Contains("Search Path=", StringComparison.OrdinalIgnoreCase)
        || value.Contains("Application Name=", StringComparison.OrdinalIgnoreCase)
        || value.Contains("Include Error Details=", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Appends a sibling "Password" property to a Redis connection string when
    /// the string itself does not already carry credentials. A bare endpoint
    /// such as "host:6371" plus a neighboring "Password" property becomes
    /// "host:6371,password=..."; a string that already has a password is
    /// returned unchanged so the stored credential wins over the sibling.
    /// </summary>
    private static string WithRedisPassword(string connectionString, string password)
    {
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(password))
        {
            return connectionString;
        }

        ConfigurationOptions options;
        try
        {
            options = ConfigurationOptions.Parse(connectionString);
        }
        catch
        {
            // Not parseable as Redis options; nothing safe to merge into.
            return connectionString;
        }

        if (options.EndPoints.Count == 0)
        {
            // Not a Redis endpoint string; do not rewrite a non-Redis connection.
            return connectionString;
        }

        if (!string.IsNullOrWhiteSpace(options.Password))
        {
            // The connection string already names a password: keep it.
            return connectionString;
        }

        options.Password = password;
        return options.ToString();
    }

    private static bool TryGetCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
