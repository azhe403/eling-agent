using System.Text.RegularExpressions;
using MongoDB.Driver;

namespace Eling.Core.Database.Mongo;

/// <summary>
/// A MongoDB connection string split into its parts, so one part can change while
/// everything else - the replica set members, the options - stays as written.
/// The driver's own builder cannot do this: its text form redacts the credentials.
/// </summary>
public sealed partial class MongoConnectionUrl
{
    public const int DefaultPort = 27017;

    private const string AuthSourceOption = "authSource";

    private readonly string _scheme;
    private string _members;
    private string _options;

    private MongoConnectionUrl(string scheme, string members, string options)
    {
        _scheme = scheme;
        _members = members;
        _options = options;
    }

    public string? Username { get; private set; }

    public string? Password { get; private set; }

    public string? Database { get; private set; }

    /// <summary>The first member; a replica set can list more.</summary>
    public string Host { get; private set; } = string.Empty;

    public int Port { get; private set; } = DefaultPort;

    /// <summary>Whether the text is written as a MongoDB URL, valid or not.</summary>
    public static bool HasScheme(string value) =>
        value.StartsWith("mongodb://", StringComparison.OrdinalIgnoreCase)
        || value.StartsWith("mongodb+srv://", StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a connection string, or returns null when the driver would not accept it.</summary>
    public static MongoConnectionUrl? TryParse(string value)
    {
        var match = UrlPattern().Match(value.Trim());
        if (!match.Success) return null;

        MongoUrl url;
        try
        {
            url = new MongoUrl(value.Trim());
        }
        catch (Exception)
        {
            // Unreadable is an answer here, not a failure: the caller decides.
            return null;
        }

        var first = url.Servers.First();
        return new MongoConnectionUrl(match.Groups["scheme"].Value, match.Groups["members"].Value, match.Groups["options"].Value)
        {
            Host = first.Host,
            Port = first.Port,
            Username = Blank(url.Username),
            Password = Blank(url.Password),
            Database = Blank(url.DatabaseName),
        };
    }

    /// <summary>A new connection string; an account authenticates against admin, where it is usually created.</summary>
    /// <exception cref="ArgumentException">A field is missing or not valid.</exception>
    public static MongoConnectionUrl Create(ManualConnectionFields fields)
    {
        var url = new MongoConnectionUrl("mongodb", string.Empty, string.Empty);
        url.SetAddress(Blank(fields.Host), fields.Port ?? DefaultPort);
        url.SetAccount(Blank(fields.Username), Blank(fields.Password));
        url.SetDatabase(fields.Database);
        return url;
    }

    /// <summary>
    /// Layers typed fields over the stored string. A blank field keeps what was
    /// stored, except the database, where blank means none.
    /// </summary>
    /// <exception cref="ArgumentException">A field is not valid.</exception>
    public void Apply(ManualConnectionFields entered)
    {
        var host = Blank(entered.Host) ?? Host;
        var port = entered.Port ?? Port;
        // The form only shows the first member, so the others stay unless it changed.
        if (!string.Equals(host, Host, StringComparison.OrdinalIgnoreCase) || port != Port) SetAddress(host, port);

        SetAccount(Blank(entered.Username) ?? Username, Blank(entered.Password) ?? Password);
        SetDatabase(entered.Database);
    }

    /// <summary>The connection string with the password replaced, for showing to a person.</summary>
    public string ToMaskedString() => Format(Password is null ? null : "***");

    /// <summary>The full connection string, password included.</summary>
    public string ToConnectionString() => Format(Password is null ? null : Uri.EscapeDataString(Password));

    /// <summary>Masked, so a stray log line never carries the password.</summary>
    public override string ToString() => ToMaskedString();

    private string Format(string? password)
    {
        var account = Username is null
            ? string.Empty
            : Uri.EscapeDataString(Username) + (password is null ? string.Empty : ":" + password) + "@";
        var options = _options.Length == 0 ? string.Empty : "?" + _options;
        return $"{_scheme}://{account}{_members}/{Database}{options}";
    }

    private void SetAddress(string? host, int port)
    {
        if (host is null) throw new ArgumentException("host must not be blank.", nameof(host));
        if (port is < 1 or > 65535) throw new ArgumentException("port must be between 1 and 65535.", nameof(port));

        // A '/', '@' or ',' in the host would shift the rest of the URL.
        var kind = Uri.CheckHostName(host);
        if (kind == UriHostNameType.Unknown)
        {
            throw new ArgumentException("host must be a valid host name or address.", nameof(host));
        }

        Host = host;
        Port = port;
        var name = kind == UriHostNameType.IPv6 && !host.StartsWith('[') ? $"[{host}]" : host;
        // An SRV record carries the port itself; the driver refuses one here.
        _members = _scheme.Contains("+srv", StringComparison.OrdinalIgnoreCase) ? name : $"{name}:{port}";
    }

    private void SetAccount(string? username, string? password)
    {
        if (username is null && password is not null)
        {
            throw new ArgumentException("a password needs a username.", nameof(username));
        }

        // Without an authSource the driver uses the database in the path, where
        // the account usually does not exist. A string that already had an
        // account keeps the source it was working with.
        if (username is not null && Username is null && !_options.Contains(AuthSourceOption + "=", StringComparison.OrdinalIgnoreCase))
        {
            _options = _options.Length == 0 ? $"{AuthSourceOption}=admin" : $"{_options}&{AuthSourceOption}=admin";
        }

        Username = username;
        Password = password;
    }

    private void SetDatabase(string? database)
    {
        var name = Blank(database)?.Trim();
        // MongoDB refuses most of these itself; the rest would break the URL.
        if (name is not null && name.IndexOfAny(['/', '\\', '.', ' ', '"', '$', '?', '&', '%', '#', '@']) >= 0)
        {
            throw new ArgumentException("database is not a valid MongoDB database name.", nameof(database));
        }

        Database = name;
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex(
        @"^(?<scheme>mongodb(?:\+srv)?)://(?:[^@/]*@)?(?<members>[^/?@]+)(?:/[^?]*)?(?:\?(?<options>.*))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();
}
