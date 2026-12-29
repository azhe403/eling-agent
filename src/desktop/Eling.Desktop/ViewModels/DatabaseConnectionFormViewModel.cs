using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Eling.Core.Database;
using Eling.Desktop.Models;
using ReactiveUI;
using ReactiveUI.Reactive;

namespace Eling.Desktop.ViewModels;

/// <summary>
/// The fields of one connection, for a new one or an existing one. A stored password
/// is never read back: a blank password keeps it.
/// </summary>
public class DatabaseConnectionFormViewModel : ViewModelBase
{
    private readonly DatabaseConnectionDto? _storedConnection;
    private string _nameText = "";
    private bool _isNameEdited;
    private string _providerText = "Sqlite";
    private bool _isRaw;
    private string _connectionStringText = "";
    private string _hostText = "";
    private string _portText = "";
    private string _databaseText = "";
    private string _usernameText = "";
    private string _passwordText = "";
    private string _filePathText = "";

    public DatabaseConnectionFormViewModel(DatabaseConnectionDto? stored, IEnumerable<string> groups)
    {
        _storedConnection = stored;
        GroupOptions = groups.ToList();
        foreach (var view in stored?.DataViews ?? []) DataViews.Add(new DataViewFormRow(view.Name, view.Pattern));
        if (stored is null) return;

        var details = stored.Details;
        _nameText = stored.Name;
        _isNameEdited = true;
        _providerText = stored.Provider ?? "Sqlite";
        _isRaw = details is null;
        _hostText = details?.Host ?? "";
        _portText = details?.Port?.ToString(CultureInfo.InvariantCulture) ?? "";
        _databaseText = details?.Database ?? "";
        _usernameText = details?.Username ?? "";
        _filePathText = details?.FilePath ?? "";
        Environment = stored.EnvironmentDisplay;
        Group = stored.Group ?? "";
        ReadOnly = stored.ReadOnly;
        AllowAgentInsert = stored.AllowAgentInsert;
        AllowAgentUpdate = stored.AllowAgentUpdate;
        AllowAgentDelete = stored.AllowAgentDelete;
        AllowAgentDdl = stored.AllowAgentDdl;
        AllowAgentDrop = stored.AllowAgentDrop;
        AllowAgentMutations = stored.AllowAgentMutations;
        RequireApproval = stored.RequireApprovalForMutations;
        AllowRedisSet = stored.AllowRedisSet;
        AllowRedisExpire = stored.AllowRedisExpire;
        AllowRedisDelete = stored.AllowRedisDelete;
        ShowIndicesAsDataViews = stored.ShowIndicesAsDataViews;
    }

    public static IReadOnlyList<string> Providers { get; } = ["Sqlite", "MySql", "Redis", "PostgreSql", "Elasticsearch"];

    public static IReadOnlyList<string> Environments { get; } = ["Development", "Staging", "Production"];

    /// <summary>The id of the edited connection, or null for a new one.</summary>
    public string? Id => _storedConnection?.Id;

    public bool IsNew => _storedConnection is null;

    public bool IsEdit => !IsNew;

    public string Title => IsNew ? "New connection" : $"Edit {_storedConnection!.Name}";

    public string Name
    {
        get => _isNameEdited ? _nameText : DerivedName();
        set
        {
            if (value == Name) return;
            _isNameEdited = true;
            _nameText = value ?? "";
            RaiseAll();
        }
    }

    public string Provider
    {
        get => _providerText;
        set
        {
            if (string.IsNullOrEmpty(value) || value == _providerText) return;
            _providerText = value;
            // The fields of the provider we leave do not apply to the next one.
            if (IsSqlite) _hostText = _portText = _databaseText = _usernameText = _passwordText = "";
            else _filePathText = "";
            DatabaseNames.Clear();
            RaiseAll();
        }
    }

    public bool IsRaw
    {
        get => _isRaw;
        set { _isRaw = value; RaiseAll(); }
    }

    public string ConnectionString
    {
        get => _connectionStringText;
        set { _connectionStringText = value ?? ""; RaiseAll(); }
    }

    public string Host
    {
        get => _hostText;
        set { _hostText = value ?? ""; RaiseAll(); }
    }

    public string Port
    {
        get => _portText;
        set { _portText = value ?? ""; RaiseAll(); }
    }

    public string Database
    {
        get => _databaseText;
        set { _databaseText = value ?? ""; RaiseAll(); }
    }

    public string Username
    {
        get => _usernameText;
        set { _usernameText = value ?? ""; RaiseAll(); }
    }

    public string Password
    {
        get => _passwordText;
        set { _passwordText = value ?? ""; RaiseAll(); }
    }

    public string FilePath
    {
        get => _filePathText;
        set { _filePathText = value ?? ""; RaiseAll(); }
    }

    public string Environment { get; set; } = "Development";
    public string Group { get; set; } = "";
    public bool ReadOnly { get; set; } = true;
    public bool AllowAgentInsert { get; set; }
    public bool AllowAgentUpdate { get; set; }
    public bool AllowAgentDelete { get; set; }
    public bool AllowAgentDdl { get; set; }
    public bool AllowAgentDrop { get; set; }
    public bool AllowAgentMutations { get; set; }
    public bool RequireApproval { get; set; } = true;
    public bool AllowRedisSet { get; set; }
    public bool AllowRedisExpire { get; set; }
    public bool AllowRedisDelete { get; set; }
    /// <summary>Elasticsearch only: the index list opens grouped into data-view rows.</summary>
    public bool ShowIndicesAsDataViews { get; set; }

    public IReadOnlyList<string> GroupOptions { get; }

    public ObservableCollection<string> DatabaseNames { get; } = [];

    public bool IsSqlite => Provider == "Sqlite";
    public bool ShowRawFields => IsRaw;
    public bool ShowFileField => !IsRaw && IsSqlite;
    public bool ShowServerFields => !IsRaw && !IsSqlite;
    public bool ShowDatabaseField => ShowServerFields && Provider != "Elasticsearch";
    public bool ShowRedisFlags => IsEdit && Provider == "Redis";
    public bool ShowEsFlags => Provider == "Elasticsearch";

    /// <summary>The hand-written data views of an Elasticsearch connection, edited in the form.</summary>
    public ObservableCollection<DataViewFormRow> DataViews { get; } = [];

    public void AddDataView() => DataViews.Add(new DataViewFormRow("", ""));

    public void RemoveDataView(DataViewFormRow row) => DataViews.Remove(row);

    public string PasswordHint => IsNew ? "password" : "password (leave empty to keep the stored one)";

    public string PortHint => Provider switch
    {
        "MySql" => "port (3306)",
        "PostgreSql" => "port (5432)",
        _ => "port",
    };

    public bool IsPortInvalid =>
        Port.Trim().Length > 0
        && !(int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is >= 1 and <= 65535);

    public bool IsReady
    {
        get
        {
            if (IsPortInvalid) return false;
            var named = IsEdit || Name.Trim().Length > 0;
            if (IsRaw) return IsEdit || (named && ConnectionString.Trim().Length > 0);
            return named && (IsSqlite ? FilePath : Host).Trim().Length > 0;
        }
    }

    public ManualConnectionFields ManualFields() => IsSqlite
        ? new(null, null, null, null, null, Trimmed(FilePath))
        : new(
            Trimmed(Host),
            int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) ? port : null,
            Trimmed(Database),
            Trimmed(Username),
            Password.Length > 0 ? Password : null,
            null);

    /// <summary>The body of the create or update request.</summary>
    public Dictionary<string, object?> Payload()
    {
        var body = new Dictionary<string, object?>
        {
            ["name"] = Name.Trim(),
            ["environment"] = Environment,
            ["readOnly"] = ReadOnly,
            ["allowAgentInsert"] = AllowAgentInsert,
            ["allowAgentUpdate"] = AllowAgentUpdate,
            ["allowAgentDelete"] = AllowAgentDelete,
            ["allowAgentDdl"] = AllowAgentDdl,
            ["allowAgentDrop"] = AllowAgentDrop,
        };
        if (IsNew)
        {
            body["provider"] = Provider;
            body["allowAgentMutations"] = false;
            body["requireApprovalForMutations"] = true;
            if (Group.Trim().Length > 0) body["group"] = Group.Trim();
        }
        else
        {
            body["allowAgentMutations"] = AllowAgentMutations;
            body["requireApprovalForMutations"] = RequireApproval;
            body["allowRedisSet"] = AllowRedisSet;
            body["allowRedisExpire"] = AllowRedisExpire;
            body["allowRedisDelete"] = AllowRedisDelete;
            body["group"] = Group.Trim();
        }

        body["showIndicesAsDataViews"] = ShowEsFlags && ShowIndicesAsDataViews;
        if (ShowEsFlags) body["dataViews"] = DataViews.Select(view => new Dictionary<string, object?> { ["name"] = view.Name, ["pattern"] = view.Pattern }).ToList();
        if (!IsRaw) body["manual"] = ManualFields();
        else if (IsNew || ConnectionString.Trim().Length > 0) body["connectionString"] = ConnectionString;
        return body;
    }

    private static string? Trimmed(string value) => value.Trim().Length > 0 ? value.Trim() : null;

    private string DerivedName()
    {
        if (IsSqlite)
        {
            var file = FilePath.Trim().Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
            var dot = file.LastIndexOf('.');
            var stem = dot >= 0 ? file[..dot] : file;
            return stem.Length > 0 ? $"{stem}@local" : "";
        }

        var host = Host.Trim();
        if (host.Length == 0) return "";
        var defaultPort = Provider switch { "Redis" => "6379", "PostgreSql" => "5432", _ => "3306" };
        var suffix = Port.Trim() is { Length: > 0 } port && port != defaultPort ? $":{port}" : "";
        var database = Database.Trim();
        return database.Length > 0 ? $"{database}@{host}{suffix}" : $"{host}{suffix}";
    }

    // Many properties hang on each other, so one change raises them all.
    private void RaiseAll() => this.RaisePropertyChanged(string.Empty);
}
